using System.Collections.Concurrent;
using System.Text;
using GameEngine.Abstractions;

namespace GameEngine.Server;

/// <summary>
/// Направление обработки: игра привязана к одному воркеру-потоку (акторная
/// модель из лекции: одна игра — один поток исполнения). Ключ маршрутизации —
/// устойчивый хэш имени игры, поэтому игры распределяются по воркерам
/// одинаково в разных процессах, а перенос игры — явная операция.
/// </summary>
public interface IGameRouter
{
    /// <summary>Индекс воркера, обслуживающего игру.</summary>
    int Route(string gameId);

    /// <summary>Всего воркеров.</summary>
    int WorkerCount { get; }
}

/// <summary>Маршрутизатор, которому сервер может сообщать о переносе и масштабировании.</summary>
public interface IMutableGameRouter : IGameRouter
{
    /// <summary>Меняет число воркеров, сохраняя корректные маршруты для игр.</summary>
    void Resize(int workerCount);

    /// <summary>Закрепляет игру за выбранным воркером.</summary>
    void Assign(string gameId, int workerId);

    /// <summary>Убирает закрепление снятой игры.</summary>
    void Remove(string gameId);
}

/// <summary>
/// Детерминированная маршрутизация: FNV-1a от UTF-8 имени игры по модулю
/// текущего числа воркеров. Явная таблица закреплений позволяет перенести игру
/// на другого воркера без изменения её хэша.
/// </summary>
public sealed class HashGameRouter : IMutableGameRouter
{
    private const ulong FnvOffset = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    private readonly ConcurrentDictionary<string, int> _routes = new(StringComparer.Ordinal);
    private int _workerCount;

    public HashGameRouter(int workerCount)
    {
        Require.That(workerCount > 0,
            () => new ArgumentOutOfRangeException(nameof(workerCount), "Worker count must be positive."));
        _workerCount = workerCount;
    }

    public int WorkerCount => Volatile.Read(ref _workerCount);

    public int Route(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        return _routes.GetValueOrDefault(gameId, DefaultRoute(gameId));
    }

    public void Resize(int workerCount)
    {
        Require.That(workerCount > 0,
            () => new ArgumentOutOfRangeException(nameof(workerCount), "Worker count must be positive."));
        Volatile.Write(ref _workerCount, workerCount);
        foreach (var pair in _routes.Where(pair => pair.Value >= workerCount).ToArray())
        {
            _routes[pair.Key] = DefaultRoute(pair.Key);
        }
    }

    public void Assign(string gameId, int workerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        Require.That(workerId >= 0 && workerId < WorkerCount,
            () => new ArgumentOutOfRangeException(nameof(workerId), "Worker id is outside the pool."));
        _routes[gameId] = workerId;
    }

    public void Remove(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        _routes.TryRemove(gameId, out _);
    }

    public static ulong StableHash(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        unchecked
        {
            var hash = FnvOffset;
            foreach (var octet in Encoding.UTF8.GetBytes(value))
            {
                hash ^= octet;
                hash *= FnvPrime;
            }

            return hash;
        }
    }

    private int DefaultRoute(string gameId) =>
        (int)(StableHash(gameId) % (uint)WorkerCount);
}

/// <summary>Снимок состояния одного воркера для наблюдаемости.</summary>
public sealed record WorkerSnapshot(
    int WorkerId,
    bool IsBusy,
    int DispatchedGames,
    long CompletedCycles,
    string? CurrentGameId)
{
    public int QueueDepth { get; init; }
    public int QueueCapacity { get; init; }
    public long QueueEnqueued { get; init; }
    public long QueueRejected { get; init; }
    public int QueuePeakDepth { get; init; }
}
