using System.Text.Json;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.IoC;
using GameEngine.Policies.SpaceArena;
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

        _host = new GameHost(BuildMatch(gameId));
        _host.Session.Start();
    }

    private GameBuildResult BuildMatch(string gameId)
    {
        var compiled = new DslCompiler(ArenaPolicies.Bindings).Compile(_source);
        var adapters = AdapterFactoryBuilder.Create(typeof(MovementPolicies).Assembly);
        return new GameBuilder(gameId, adapters, new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .Build();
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
        var gameId = _host.Session.Definition.Id;
        _host.Restart(() => BuildMatch(gameId));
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
        IReadOnlyDictionary<string, JsonElement>? arguments) =>
        arguments?.ToDictionary(
            pair => pair.Key,
            pair => FromJson(pair.Value),
            StringComparer.Ordinal) ?? new Dictionary<string, object?>(StringComparer.Ordinal);

    public static object? FromJson(JsonElement value) => ValueKindReaders[value.ValueKind](value);

    /// <summary>Чтение JSON-значения: вид значения выбирает обработчик.</summary>
    private static readonly IReadOnlyDictionary<JsonValueKind, Func<JsonElement, object?>> ValueKindReaders =
        new Dictionary<JsonValueKind, Func<JsonElement, object?>>
        {
            [JsonValueKind.Null] = _ => null,
            [JsonValueKind.Undefined] = _ => null,
            [JsonValueKind.String] = value => value.GetString(),
            [JsonValueKind.Number] = ReadNumber,
            [JsonValueKind.True] = _ => true,
            [JsonValueKind.False] = _ => false,
            [JsonValueKind.Object] = ReadObject,
            [JsonValueKind.Array] = value => value.EnumerateArray().Select(FromJson).ToArray(),
        };

    private static object? ReadNumber(JsonElement value) =>
        IntegerReaders[value.TryGetInt32(out var integer)](value, integer);

    /// <summary>Число: 32-битное целое — int, 64-битное — long, прочее — double.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<JsonElement, int, object?>> IntegerReaders =
        new Dictionary<bool, Func<JsonElement, int, object?>>
        {
            [true] = (_, integer) => integer,
            [false] = ReadLongNumber,
        };

    private static object? ReadLongNumber(JsonElement value, int _) =>
        LongReaders[value.TryGetInt64(out var longInteger)](value, longInteger);

    /// <summary>Число: 64-битное целое — long, прочее — double.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<JsonElement, long, object?>> LongReaders =
        new Dictionary<bool, Func<JsonElement, long, object?>>
        {
            [true] = (_, longInteger) => longInteger,
            [false] = (value, _) => value.GetDouble(),
        };

    private static object? ReadObject(JsonElement value)
    {
        var hasX = TryGetProperty(value, "x", out var x);
        var hasY = TryGetProperty(value, "y", out var y);
        return VectorReaders[hasX && hasY](value, x, y);
    }

    /// <summary>Объект: пара числовых x/y — вектор, прочее — словарь свойств.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<JsonElement, JsonElement, JsonElement, object?>>
        VectorReaders = new Dictionary<bool, Func<JsonElement, JsonElement, JsonElement, object?>>
        {
            [true] = (_, x, y) => new Vector2(Coordinate(x), Coordinate(y)),
            [false] = (value, _, _) => value.EnumerateObject().ToDictionary(
                property => property.Name,
                property => FromJson(property.Value),
                StringComparer.OrdinalIgnoreCase),
        };

    /// <summary>Координата вектора: число или ноль, когда поле не число.</summary>
    private static double Coordinate(JsonElement value) =>
        Coordinates[value.ValueKind == JsonValueKind.Number](value);

    /// <summary>Чтение координаты: нечисловое поле — ноль.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<JsonElement, double>> Coordinates =
        new Dictionary<bool, Func<JsonElement, double>>
        {
            [true] = value => value.GetDouble(),
            [false] = _ => 0,
        };

    private static bool TryGetProperty(JsonElement value, string name, out JsonElement result) =>
        value.TryGetProperty(name, out result) ||
        TryGetPropertyByOrdinalIgnoreCase(value, name, out result);

    private static bool TryGetPropertyByOrdinalIgnoreCase(JsonElement value, string name, out JsonElement result)
    {
        // Точное совпадение не нашлось: ищем свойство без учёта регистра.
        var match = value.EnumerateObject().FirstOrDefault(property =>
            string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase));
        result = match.Value;
        return match.Name is not null;
    }
}
