using GameEngine.Abstractions;

namespace GameEngine.Server;

/// <summary>
/// Направление обработки: игра привязана к одному воркеру-потоку (акторная
/// модель из лекции: одна игра — один поток исполнения). Ключ маршрутизации —
/// hash(gameId), поэтому игры распределяются по воркерам детерминированно, а
/// перемещение игры на другой воркер — это явная операция, а не гонка.
/// </summary>
public interface IGameRouter
{
    /// <summary>Индекс воркера, обслуживающего игру.</summary>
    int Route(string gameId);

    /// <summary>Всего воркеров.</summary>
    int WorkerCount { get; }
}

/// <summary>Детерминированная маршрутизация по hash(gameId) mod workerCount.</summary>
public sealed class HashGameRouter : IGameRouter
{
    public HashGameRouter(int workerCount)
    {
        if (workerCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(workerCount), "Worker count must be positive.");
        }

        WorkerCount = workerCount;
    }

    public int WorkerCount { get; }

    public int Route(string gameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        return Math.Abs(string.GetHashCode(gameId, StringComparison.Ordinal)) % WorkerCount;
    }
}

/// <summary>Снимок состояния одного воркера для наблюдаемости.</summary>
public sealed record WorkerSnapshot(
    int WorkerId,
    bool IsBusy,
    int DispatchedGames,
    long CompletedCycles,
    string? CurrentGameId);
