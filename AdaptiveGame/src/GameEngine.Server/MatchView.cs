using GameEngine.Abstractions;

namespace GameEngine.Server;

/// <summary>Объект матча в HTTP-снимке состояния.</summary>
public sealed record MatchObjectView(
    string Id,
    string Type,
    bool Destroyed,
    IReadOnlyDictionary<string, object?> Properties);

/// <summary>Снимок состояния матча для API и админ-панели.</summary>
public sealed record MatchStateView(
    string Id,
    string Status,
    int Tick,
    long Sequence,
    int QueueCount,
    bool AutoTick,
    int AutoTickIntervalMs,
    string? WinnerTeam,
    int Placement,
    IReadOnlyList<MatchObjectView> Objects);

/// <summary>Одно событие матча в ленте клиента.</summary>
public sealed record MatchEventView(
    int Index,
    string Type,
    string Message,
    IReadOnlyDictionary<string, object?> Data);

/// <summary>Ответ ленты событий матча.</summary>
public sealed record MatchEventFeedView(int Total, IReadOnlyList<MatchEventView> Events);

/// <summary>Результат ручного тика матча.</summary>
public sealed record MatchTickView(
    bool CommandExecuted,
    long? Sequence,
    string? CommandKey,
    string? Error);

/// <summary>Состояние авто-тика матча.</summary>
public sealed record MatchSimulationView(string Id, bool AutoTick, int IntervalMs);

/// <summary>Запрос переноса матча на другого воркера.</summary>
public sealed record MigrateMatchRequest(int WorkerId);

/// <summary>Запрос изменения размера пула воркеров.</summary>
public sealed record ScaleWorkersRequest(int Count);

/// <summary>Сводка по матчу для списка /api/matches.</summary>
public sealed record MatchSummaryView(
    string Id,
    string Status,
    int Tick,
    long Sequence,
    int QueueCount,
    bool AutoTick,
    string? WinnerTeam,
    int Placement);
