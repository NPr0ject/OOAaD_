using GameEngine.Abstractions;
using GameEngine.Runtime;

namespace GameEngine.Serialization;

public static class GameSessionSerializationExtensions
{
    public static GameSnapshot Snapshot(this GameSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return GameSnapshotFactory.Capture(session);
    }
}

/// <summary>
/// Host-операции FR-17: Pause/Snapshot/Stop/Start/Resume.
/// Start всегда явно выбирает режим: StartNew или StartFromSnapshot.
/// </summary>
public sealed class GameHost
{
    private GameBuildResult _game;

    public GameHost(GameBuildResult game)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
    }

    public GameBuildResult Game => _game;

    public GameSession Session => _game.Session;

    public GameSnapshot? LastSnapshot { get; private set; }

    public void Pause() => Session.Pause();

    public void Resume() => Session.Resume();

    /// <summary>Мягкий stop: очередь дорабатывает, затем игра уходит в Stopped.</summary>
    public void SoftStop()
    {
        Session.RequestSoftStop();
        while (Session.World.Status == GameStatus.Running)
        {
            Session.Tick();
        }
    }

    public GameSnapshot Snapshot()
    {
        LastSnapshot = Session.Snapshot();
        return LastSnapshot;
    }

    public void Stop()
    {
        // Завершённая игра не снимается и не останавливается повторно.
        HostStopPaths[State.IsFinished](this);
    }

    /// <summary>Остановка host-а: завершённая игра уже финальна, активная снимается и останавливается.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<GameHost>> HostStopPaths =
        new Dictionary<bool, Action<GameHost>>
        {
            // Игра уже завершена (IsFinished): снапшот и Stop не имеют смысла.
            [true] = _ => { },

            // Активная игра: снимок сохраняется как LastSnapshot, сессия останавливается.
            [false] = host =>
            {
                host.Snapshot();
                host.Session.Stop();
            },
        };

    /// <summary>Начать новую игру. Фабрика должна вернуть Build(), а не BuildAndStart().</summary>
    public void StartNew(Func<GameBuildResult> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        EnsureStoppedOrNotStarted();

        var next = factory();
        next.Session.Start();
        _game = next;
    }

    /// <summary>
    /// Восстановить игру из snapshot. Фабрика должна вернуть Build(), а не BuildAndStart().
    /// </summary>
    public void StartFromSnapshot(GameSnapshot snapshot, Func<GameBuildResult> factory)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(factory);
        EnsureStoppedOrNotStarted();

        var next = factory();
        next.Session.Start();
        GameMigrator.Cold(snapshot, next);
        _game = next;
        LastSnapshot = snapshot;
    }

    /// <summary>
    /// Перезапуск текущей игры: snapshot → остановка → пересоздание фабрикой →
    /// restore из snapshot. Игра продолжает с того же тика и sequence.
    /// </summary>
    public GameBuildResult Restart(Func<GameBuildResult> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);

        var snapshot = Snapshot();
        Session.Stop();
        var next = factory();
        GameMigrator.Cold(snapshot, next);
        _game = next;
        LastSnapshot = snapshot;
        return next;
    }

    public void StartFromLastSnapshot(Func<GameBuildResult> factory)
    {
        Require.That(LastSnapshot is not null,
            () => new InvalidOperationException("No snapshot has been captured yet."));
        StartFromSnapshot(LastSnapshot!, factory);
    }

    /// <summary>
    /// Узкий вид мира, который нужен host-операциям: только статус игры.
    /// </summary>
    private IGameState State => Session.World;

    private void EnsureStoppedOrNotStarted()
    {
        var state = State;
        Require.That(state.Status is (
                GameStatus.Created or
                GameStatus.Lobby or
                GameStatus.Finished or
                GameStatus.Failed or
                GameStatus.Stopped),
            () => new InvalidOperationException(
                $"Cannot start a new game while current status is {state.Status}; " +
                "pause/stop it explicitly first."));
    }
}
