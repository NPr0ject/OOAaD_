namespace GameEngine.Abstractions;

/// <summary>
/// Состояние матча: статус, победитель и счётчики исполнения.
/// Узкий контракт для команд и правил, которым нужен только жизненный цикл.
/// </summary>
public interface IGameState
{
    GameStatus Status { get; set; }

    string? WinnerTeam { get; set; }

    int Tick { get; set; }

    long Sequence { get; set; }

    /// <summary>Игра в терминальном статусе (finished/failed/stopped).</summary>
    bool IsFinished =>
        Status is GameStatus.Finished or GameStatus.Failed or GameStatus.Stopped;
}

/// <summary>Хранилище игровых объектов мира.</summary>
public interface IGameObjectStore
{
    IReadOnlyCollection<IGameItem> Objects { get; }

    IGameItem? Find(string id);

    void Add(IGameItem item);

    bool Remove(string id);

    IEnumerable<IGameItem> FindByType(string type);

    IEnumerable<IGameItem> Alive();
}

/// <summary>Набор уничтоженных объектов: кто помечен destroyed и кто ещё жив.</summary>
public interface IDestroyedObjectSet
{
    IReadOnlyCollection<string> Destroyed { get; }

    void MarkDestroyed(string id);

    bool UnmarkDestroyed(string id);

    bool IsDestroyed(string id);
}

/// <summary>Состояние матчмейкинга: режим, статус подбора и команды игроков.</summary>
public interface IMatchmakingState
{
    MatchmakingStatus MatchmakingStatus { get; set; }

    string? Mode { get; set; }

    IReadOnlyDictionary<string, string> PlayerTeams { get; }

    void AssignPlayer(string playerId, string team);
}

/// <summary>
/// Детерминированный RNG мира. Отдельный контракт нужен DSL и правилам,
/// которые используют случайность, но не состояние матча.
/// </summary>
public interface IRandomState
{
    GameRandom Random { get; }
}

/// <summary>
/// Агрегат состояния мира. Сохраняется для совместимости и для потребителей,
/// которым действительно нужен полный доступ (снимки, hosting, HTTP-фасад).
/// Узкие потребители зависят от <see cref="IGameState"/>,
/// <see cref="IGameObjectStore"/>, <see cref="IDestroyedObjectSet"/>,
/// <see cref="IMatchmakingState"/> и <see cref="IRandomState"/>.
/// </summary>
public interface IGameWorld :
    IGameState,
    IGameObjectStore,
    IDestroyedObjectSet,
    IMatchmakingState,
    IRandomState
{
}
