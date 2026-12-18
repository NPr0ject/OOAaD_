using System.Text.Json;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.IoC;
using GameEngine.Runtime;
using GameEngine.Serialization;

namespace GameEngine.Http;

public sealed record GameHttpObject(
    string Id,
    string Type,
    bool Destroyed,
    IReadOnlyDictionary<string, object?> Properties);

public sealed record GameHttpState(
    string GameId,
    GameStatus Status,
    int Tick,
    long Sequence,
    MatchmakingStatus MatchmakingStatus,
    string? WinnerTeam,
    IReadOnlyList<GameHttpObject> Objects,
    int QueueCount = 0);

public sealed record CommandRequest(
    string Key,
    Dictionary<string, JsonElement>? Arguments,
    string? IdempotencyKey);

/// <summary>
/// HTTP-facing facade over one GameHost. Kept separate from endpoint mapping so
/// the request/response behavior can be tested without starting Kestrel.
/// </summary>
public sealed class GameHttpRuntime
{
    private readonly GameHost _host;
    private readonly string _source;

    public GameHttpRuntime(string gameId, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        _source = source;

        var compiled = new DslCompiler().Compile(source);
        var build = new GameBuilder(
                gameId,
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .Build();

        _host = new GameHost(build);
        _host.Session.Start();
    }

    public GameSession Session => _host.Session;

    public GameSnapshot Snapshot() => _host.Snapshot();

    public string SnapshotJson() => GameSnapshotSerializer.ToJson(_host.Snapshot());

    public void Pause() => _host.Pause();

    public void Resume() => _host.Resume();

    public void Stop() => _host.Stop();

    /// <summary>Мягкий stop: очередь дорабатывает, затем игра уходит в Stopped.</summary>
    public void SoftStop() => _host.SoftStop();

    /// <summary>
    /// Перезапуск: текущее состояние уходит в snapshot, сессия пересоздаётся из
    /// исходного DSL и восстанавливается из snapshot (cold migration внутри
    /// одного процесса) — игра продолжает с того же тика.
    /// </summary>
    public void Restart()
    {
        var compiled = new DslCompiler().Compile(_source);
        _host.Restart(() => new GameBuilder(
                _host.Session.Definition.Id,
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .Build());
    }

    /// <summary>
    /// Добавляет правило через конструктор правил во время работы игры.
    /// Возвращает false, если правило с таким именем уже зарегистрировано.
    /// </summary>
    public bool AddRule(RuleSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return Session.Rules.Add(RuleComposer.Compose(spec));
    }

    public EnqueueResult Enqueue(CommandRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Key);

        return _host.Session.Enqueue(
            request.Key,
            FromArguments(request.Arguments),
            request.IdempotencyKey);
    }

    public TickResult Tick() => _host.Session.Tick();

    public GameHttpState State()
    {
        var world = _host.Session.World;
        return new GameHttpState(
            _host.Session.Definition.Id,
            world.Status,
            world.Tick,
            world.Sequence,
            world.MatchmakingStatus,
            world.WinnerTeam,
            world.Objects
                .OrderBy(item => item.Id, StringComparer.Ordinal)
                .Select(item => new GameHttpObject(
                    item.Id,
                    item.Type,
                    world.IsDestroyed(item.Id),
                    item.Properties))
                .ToArray(),
            _host.Session.Queue.Count);
    }

    public static IReadOnlyDictionary<string, object?> FromArguments(
        IReadOnlyDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null || arguments.Count == 0)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        }

        return arguments.ToDictionary(
            pair => pair.Key,
            pair => FromJson(pair.Value),
            StringComparer.Ordinal);
    }

    public static object? FromJson(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            case JsonValueKind.String:
                return value.GetString();
            case JsonValueKind.Number when value.TryGetInt32(out var integer):
                return integer;
            case JsonValueKind.Number when value.TryGetInt64(out var longInteger):
                return longInteger;
            case JsonValueKind.Number:
                return value.GetDouble();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Object when
                TryGetProperty(value, "x", out var x) &&
                TryGetProperty(value, "y", out var y):
                return new Vector2(
                    x.ValueKind == JsonValueKind.Number ? x.GetDouble() : 0,
                    y.ValueKind == JsonValueKind.Number ? y.GetDouble() : 0);
            case JsonValueKind.Object:
                return value.EnumerateObject().ToDictionary(
                    property => property.Name,
                    property => FromJson(property.Value),
                    StringComparer.OrdinalIgnoreCase);
            case JsonValueKind.Array:
                return value.EnumerateArray()
                    .Select(FromJson)
                    .ToArray();
            default:
                return value.ToString();
        }
    }

    private static bool TryGetProperty(JsonElement value, string name, out JsonElement result)
    {
        if (value.TryGetProperty(name, out result))
        {
            return true;
        }

        foreach (var property in value.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                result = property.Value;
                return true;
            }
        }

        result = default;
        return false;
    }
}
