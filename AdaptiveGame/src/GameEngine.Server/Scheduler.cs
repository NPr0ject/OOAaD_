using System.Collections.Concurrent;
using GameEngine.Runtime;

namespace GameEngine.Server;

/// <summary>
/// Планировщик из лекционного конспекта: определяет, какой игре отдать
/// предпочтение на конкретном воркере, возвращая порядок обхода игр.
/// </summary>
public interface IGameScheduler
{
    /// <summary>Порядок обхода игр воркера для одного тика.</summary>
    IReadOnlyList<GameBuildResult> Order(int workerId, IReadOnlyList<GameBuildResult> games);
}

/// <summary>
/// Круговой обход: порядок игр воркера сдвигается на каждом вызове, поэтому при
/// постоянной нехватке процессорного времени игры обслуживаются по очереди, а
/// голодание одной игры исключается.
/// </summary>
public sealed class RoundRobinScheduler : IGameScheduler
{
    private readonly ConcurrentDictionary<int, int> _cursors = new();

    public IReadOnlyList<GameBuildResult> Order(int workerId, IReadOnlyList<GameBuildResult> games)
    {
        var offset = _cursors.AddOrUpdate(workerId, 1, static (_, current) => current + 1) %
            Math.Max(1, games.Count);
        return games.Skip(offset).Concat(games.Take(offset)).ToArray();
    }
}
