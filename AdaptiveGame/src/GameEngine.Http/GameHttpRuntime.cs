using System.Text.Json;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.IoC;
using GameEngine.Policies.Collisions;
using GameEngine.Policies.SpaceArena;
using GameEngine.Runtime;
using GameEngine.Serialization;

namespace GameEngine.Http;

public sealed record GameHttpObject(
    string Id,
    string Type,
    bool Destroyed,
    IReadOnlyDictionary<string, object?> Properties,
    IReadOnlyList<string> Commands);

public sealed record GameHttpState(
    string GameId,
    GameStatus Status,
    int Tick,
    long Sequence,
    MatchmakingStatus MatchmakingStatus,
    string? WinnerTeam,
    IReadOnlyList<GameHttpObject> Objects,
    int QueueCount = 0,
    bool AutoTick = false)
{
    /// <summary>Имя статуса для клиента: числа-энумеры в JS не сравнишь со строкой.</summary>
    public string StatusName => Status.ToString();
}

public sealed record CommandRequest(
    string Key,
    Dictionary<string, JsonElement>? Arguments,
    string? IdempotencyKey);

/// <summary>Событие для HTTP-клиента: индекс — позиция в полной ленте движка,
/// клиент по нему докачивает только новое. Данные предварительно упрощены до
/// JSON-безопасных значений.</summary>
public sealed record GameHttpEvent(
    int Index,
    string Type,
    string Message,
    IReadOnlyDictionary<string, object?> Data);

/// <summary>Ответ ленты событий: полная длина ленты и события после заданного индекса.</summary>
public sealed record GameHttpEventFeed(int Total, IReadOnlyList<GameHttpEvent> Events);

/// <summary>
/// HTTP-facing facade over one GameHost. Kept separate from endpoint mapping so
/// the request/response behavior can be tested without starting Kestrel.
/// </summary>
public sealed class GameHttpRuntime
{
    private readonly GameHost _host;
    private readonly string _source;
    private readonly InMemoryGameEventSink _events;

    /// <summary>Capability-ключи по типам объектов: для кнопок команд в арене.</summary>
    private IReadOnlyDictionary<string, IReadOnlyList<string>> _commandsByType =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    public GameHttpRuntime(string gameId, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        _source = source;

        _events = new InMemoryGameEventSink();
        _host = new GameHost(BuildMatch(gameId));
        _host.Session.Start();
    }

    private GameBuildResult BuildMatch(string gameId)
    {
        var compiled = new DslCompiler(ArenaPolicies.Bindings).Compile(_source);
        _commandsByType = compiled.ObjectCapabilities.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value.Keys.ToArray(),
            StringComparer.Ordinal);
        var adapters = AdapterFactoryBuilder.Create(typeof(MovementPolicies).Assembly);
        var isArena = compiled.ObjectCapabilities.Values.Any(keys =>
            keys.Keys.Contains("Fire") || keys.Keys.Contains("Pulse"));
        var builder = new GameBuilder(gameId, adapters, _events)
            .WithCompiledGame(compiled)
            // Кинематика арены — из policy-библиотеки: инерция, столкновения и попадания снарядов.
            .WithRule(InertiaRule.Instance)
            .WithRule(CollisionCheckRule.Instance)
            .WithRule(ProjectileImpactRule.Instance);
        return ArenaFinishes[isArena](builder).Build();
    }

    private static readonly IReadOnlyDictionary<bool, Func<GameBuilder, GameBuilder>> ArenaFinishes =
        new Dictionary<bool, Func<GameBuilder, GameBuilder>>
        {
            [true] = builder => builder.WithWinCondition("arena.last-team", LastTeamStanding.Instance),
            [false] = builder => builder,
        };

    public GameSession Session => _host.Session;

    public GameSnapshot Snapshot() => _host.Snapshot();

    /// <summary>Статус мира без построения полного состояния: для насоса тиков.</summary>
    public GameStatus CurrentStatus => _host.Session.World.Status;

    /// <summary>Включён ли авто-тик: источник периодических маркер-команд в очереди.</summary>
    public bool IsAutoTickEnabled => _host.Session.IsAutoTickEnabled;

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

    /// <summary>
    /// Лента событий после заданного индекса: полная длина и хвост не длиннее
    /// <see cref="EventFeedLimit"/>. Данные события упрощаются до JSON-безопасных
    /// значений (векторы и дроби заменяются строковым представлением).
    /// </summary>
    public GameHttpEventFeed Events(int after)
    {
        // -1 означает «вся лента с самого начала».
        Require.That(after >= -1, () => new ArgumentOutOfRangeException(nameof(after)));
        var snapshot = _events.CopyEvents();
        var recent = snapshot
            .Select((gameEvent, index) => (gameEvent, index))
            .Where(pair => pair.index > after)
            .TakeLast(EventFeedLimit)
            .Select(pair => new GameHttpEvent(
                pair.index,
                pair.gameEvent.Type,
                pair.gameEvent.Message,
                EventData(pair.gameEvent.Data)))
            .ToArray();
        return new GameHttpEventFeed(snapshot.Count, recent);
    }

    /// <summary>Максимальный размер хвоста ленты в одном ответе.</summary>
    private const int EventFeedLimit = 100;

    /// <summary>Данные события: примитивы остаются, прочее — строкой (JSON-безопасно).</summary>
    private static IReadOnlyDictionary<string, object?> EventData(IReadOnlyDictionary<string, object?>? data) =>
        (data ?? new Dictionary<string, object?>()).ToDictionary(
            pair => pair.Key,
            pair => JsonSafe[pair.Value is null or string or int or long or double or bool](pair.Value),
            StringComparer.Ordinal);

    /// <summary>Приведение значения к JSON-безопасному виду.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<object?, object?>> JsonSafe =
        new Dictionary<bool, Func<object?, object?>>
        {
            [true] = value => value,
            [false] = value => value?.ToString(),
        };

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
                    item.Properties,
                    _commandsByType.GetValueOrDefault(item.Type) ?? NoCommands))
                .ToArray(),
            _host.Session.Queue.Count,
            _host.Session.IsAutoTickEnabled);
    }

    /// <summary>Пустой список команд: тип объекта без capability.</summary>
    private static readonly IReadOnlyList<string> NoCommands = Array.Empty<string>();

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
