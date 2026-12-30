using GameEngine.Abstractions;

namespace GameEngine.Server;

/// <summary>Политика переполнения очереди воркера.</summary>
public enum WorkerQueueOverflowPolicy
{
    Reject = 0,
    Wait = 1
}

/// <summary>Параметры ограниченной очереди воркера.</summary>
public sealed record WorkerQueueOptions(
    int Capacity = 1024,
    WorkerQueueOverflowPolicy OverflowPolicy = WorkerQueueOverflowPolicy.Reject,
    int EnqueueTimeoutMilliseconds = 500);

/// <summary>Снимок состояния очереди воркера для админ-состояния.</summary>
public sealed record WorkerQueueSnapshot(
    int Depth,
    int Capacity,
    long Enqueued,
    long Rejected,
    long Completed,
    int PeakDepth);

/// <summary>Очередь воркера переполнена и не приняла работу за отведённое время.</summary>
public sealed class WorkerQueueFullException() : Exception("Worker queue is full.");

/// <summary>Единица работы воркера: тик матча или барьер миграции.</summary>
public sealed record WorkerWorkItem(string GameId, WorkerQueueTicket Ticket, Action? Barrier = null);

/// <summary>
/// Резерв слота в очереди воркера. Слот занимается до постановки команды в
/// матч, чтобы переполненная очередь воркера отклоняла запрос до изменения
/// состояния игры; после тика или барьера слот освобождается.
/// </summary>
public sealed class WorkerQueueTicket
{
    private readonly WorkerCommandQueue _queue;
    private int _state;

    internal WorkerQueueTicket(WorkerCommandQueue queue, string gameId, Action? barrier)
    {
        _queue = queue;
        GameId = gameId;
        Barrier = barrier;
    }

    public string GameId { get; }

    public Action? Barrier { get; }

    public void Commit()
    {
        var previous = Interlocked.Exchange(ref _state, 1);
        Require.That(previous == 0, () => new InvalidOperationException("Worker queue ticket is not reservable."));
        _queue.Commit(this);
    }

    public void Cancel()
    {
        var previous = Interlocked.Exchange(ref _state, 2);
        _ = previous != 0 || Flow.Once(() => _queue.Cancel(this));
    }

    public void Complete()
    {
        var previous = Interlocked.Exchange(ref _state, 3);
        _ = previous != 1 || Flow.Once(() => _queue.Complete(this));
    }
}

/// <summary>
/// Ограниченная очередь воркера: учитывает зарезервированные и находящиеся
/// в работе слоты, поддерживает Reject/Wait с таймаутом, ведёт счётчики
/// enqueued/rejected/completed и пик глубины.
/// </summary>
public sealed class WorkerCommandQueue
{
    private readonly object _sync = new();
    private readonly Queue<WorkerWorkItem> _items = new();
    private readonly int _capacity;
    private readonly WorkerQueueOverflowPolicy _overflowPolicy;
    private readonly int _timeoutMilliseconds;
    private int _depth;
    private int _peakDepth;
    private long _enqueued;
    private long _rejected;
    private long _completed;

    public WorkerCommandQueue(WorkerQueueOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Require.That(options.Capacity > 0,
            () => new ArgumentOutOfRangeException(nameof(options), "Queue capacity must be positive."));
        Require.That(options.EnqueueTimeoutMilliseconds > 0,
            () => new ArgumentOutOfRangeException(nameof(options), "Enqueue timeout must be positive."));
        _capacity = options.Capacity;
        _overflowPolicy = options.OverflowPolicy;
        _timeoutMilliseconds = options.EnqueueTimeoutMilliseconds;
    }

    public int Depth
    {
        get
        {
            lock (_sync)
            {
                return _depth;
            }
        }
    }

    public bool HasPending
    {
        get
        {
            lock (_sync)
            {
                return _depth > 0;
            }
        }
    }

    public WorkerQueueTicket Reserve(string gameId, Action? barrier = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        lock (_sync)
        {
            var deadline = Environment.TickCount64 + _timeoutMilliseconds;
            while (_depth >= _capacity)
            {
                _ = _overflowPolicy != WorkerQueueOverflowPolicy.Reject || Flow.Once(RejectFull);
                var remaining = deadline - Environment.TickCount64;
                _ = remaining > 0 || Flow.Once(RejectFull);
                Monitor.Wait(_sync, (int)Math.Min(remaining, 100));
            }

            _depth++;
            _peakDepth = Math.Max(_peakDepth, _depth);
            _enqueued++;
            return new WorkerQueueTicket(this, gameId, barrier);
        }
    }

    internal void Commit(WorkerQueueTicket ticket)
    {
        lock (_sync)
        {
            _items.Enqueue(new WorkerWorkItem(ticket.GameId, ticket, ticket.Barrier));
            Monitor.PulseAll(_sync);
        }
    }

    internal void Cancel(WorkerQueueTicket ticket)
    {
        lock (_sync)
        {
            _depth = Math.Max(0, _depth - 1);
            Monitor.PulseAll(_sync);
        }
    }

    internal void Complete(WorkerQueueTicket ticket)
    {
        lock (_sync)
        {
            _depth = Math.Max(0, _depth - 1);
            _completed++;
            Monitor.PulseAll(_sync);
        }
    }

    public bool TryTake(out WorkerWorkItem item)
    {
        lock (_sync)
        {
            if (_items.Count == 0)
            {
                item = null!;
                return false;
            }

            item = _items.Dequeue();
            return true;
        }
    }

    /// <summary>Сбрасывает очередь при остановке/удалении воркера.</summary>
    public void Abandon()
    {
        lock (_sync)
        {
            _items.Clear();
            _depth = 0;
            Monitor.PulseAll(_sync);
        }
    }

    public WorkerQueueSnapshot Snapshot()
    {
        lock (_sync)
        {
            return new WorkerQueueSnapshot(_depth, _capacity, _enqueued, _rejected, _completed, _peakDepth);
        }
    }

    private void RejectFull()
    {
        _rejected++;
        throw new WorkerQueueFullException();
    }
}
