using System.Collections.Concurrent;
using GameEngine.Abstractions;

namespace GameEngine.Runtime;

public sealed record GameMetricsSnapshot(
    string GameId,
    string SessionId,
    string ScopeId,
    GameStatus Status,
    int QueueCount,
    long CommandsEnqueued,
    long CommandsExecuted,
    long CommandsRejected,
    long CommandsFailed,
    long Ticks,
    double TicksPerSecond,
    DateTimeOffset? LastActivityUtc);

/// <summary>Счётчики одной игровой сессии. Обновление потокобезопасно.</summary>
public sealed class GameMetrics
{
    private long _commandsEnqueued;
    private long _commandsExecuted;
    private long _commandsRejected;
    private long _commandsFailed;
    private long _ticks;
    private long _lastActivityUtcTicks;
    private long _firstTickUtcTicks;
    private int _queueCount;
    private int _status;

    public GameMetrics(string gameId, string sessionId, string scopeId, GameStatus status)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        GameId = gameId;
        SessionId = sessionId;
        ScopeId = scopeId;
        _status = (int)status;
    }

    public string GameId { get; }

    public string SessionId { get; }

    public string ScopeId { get; }

    public GameStatus Status => (GameStatus)Volatile.Read(ref _status);

    public int QueueCount => Volatile.Read(ref _queueCount);

    public long CommandsEnqueued => Interlocked.Read(ref _commandsEnqueued);

    public long CommandsExecuted => Interlocked.Read(ref _commandsExecuted);

    public long CommandsRejected => Interlocked.Read(ref _commandsRejected);

    public long CommandsFailed => Interlocked.Read(ref _commandsFailed);

    public long Ticks => Interlocked.Read(ref _ticks);

    public DateTimeOffset? LastActivityUtc
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastActivityUtcTicks);
            return ticks == 0
                ? null
                : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    public GameMetricsSnapshot Capture() =>
        new(
            GameId,
            SessionId,
            ScopeId,
            Status,
            QueueCount,
            CommandsEnqueued,
            CommandsExecuted,
            CommandsRejected,
            CommandsFailed,
            Ticks,
            CurrentTicksPerSecond(),
            LastActivityUtc);

    internal void SetStatus(GameStatus status) => Volatile.Write(ref _status, (int)status);

    internal void SetQueueCount(int count) => Volatile.Write(ref _queueCount, count);

    internal void OnCommandEnqueued()
    {
        Interlocked.Increment(ref _commandsEnqueued);
        Touch();
    }

    internal void OnCommandExecuted()
    {
        Interlocked.Increment(ref _commandsExecuted);
        Touch();
    }

    internal void OnCommandRejected()
    {
        Interlocked.Increment(ref _commandsRejected);
        Touch();
    }

    internal void OnCommandFailed()
    {
        Interlocked.Increment(ref _commandsFailed);
        Touch();
    }

    internal void OnTick()
    {
        var firstTick = Interlocked.Read(ref _firstTickUtcTicks);
        if (firstTick == 0)
        {
            Interlocked.CompareExchange(
                ref _firstTickUtcTicks,
                DateTimeOffset.UtcNow.UtcTicks,
                0);
        }

        Interlocked.Increment(ref _ticks);
        Touch();
    }

    private double CurrentTicksPerSecond()
    {
        var ticks = Interlocked.Read(ref _ticks);
        var firstTick = Interlocked.Read(ref _firstTickUtcTicks);
        if (ticks == 0 || firstTick == 0)
        {
            return 0;
        }

        var elapsedTicks = DateTimeOffset.UtcNow.UtcTicks - firstTick;
        var seconds = (double)elapsedTicks / TimeSpan.TicksPerSecond;
        return seconds <= 0 ? 0 : ticks / seconds;
    }

    private void Touch() =>
        Interlocked.Exchange(ref _lastActivityUtcTicks, DateTimeOffset.UtcNow.UtcTicks);
}

/// <summary>Реестр активных игр для metrics endpoint / диагностики.</summary>
public sealed class GameMetricsRegistry
{
    private readonly ConcurrentDictionary<string, GameMetrics> _sessions =
        new(StringComparer.Ordinal);

    public int ActiveGames => _sessions.Values.Count(metrics =>
        metrics.Status is GameStatus.Created
            or GameStatus.Lobby
            or GameStatus.Running
            or GameStatus.Paused);

    public void Register(GameMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        _sessions[metrics.SessionId] = metrics;
    }

    public bool Unregister(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return _sessions.TryRemove(sessionId, out _);
    }

    public IReadOnlyCollection<GameMetricsSnapshot> Snapshot() =>
        _sessions.Values
            .Select(metrics => metrics.Capture())
            .OrderBy(metrics => metrics.SessionId, StringComparer.Ordinal)
            .ToArray();

    public GameMetricsSnapshot? Find(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return _sessions.TryGetValue(sessionId, out var metrics)
            ? metrics.Capture()
            : null;
    }
}
