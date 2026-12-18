namespace GameEngine.Abstractions;

/// <summary>
/// Порт полного восстановления состояния мира (FR-13, находка №9 из
/// docs/reviewer-report.md §4.9). Транзакция откатывает мир через этот контракт и
/// не проверяет конкретный тип реализации, поэтому <c>world is GameWorld</c> в
/// <c>GameEngine.Runtime</c> больше не нужен: любой мир, которому нужен полный
/// откат, реализует порт сам.
/// <para>
/// Реализация обязана заменить состояние целиком: состав объектов и их свойства,
/// destroyed-набор, player teams, счётчики <c>Tick</c>/<c>Sequence</c>, статусы и
/// состояние детерминированного RNG (если <paramref name="randomState"/> задан).
/// </para>
/// </summary>
public interface IRestorableWorldState
{
    void RestoreState(
        GameStatus status,
        MatchmakingStatus matchmakingStatus,
        string? mode,
        string? winnerTeam,
        int tick,
        long sequence,
        IEnumerable<IGameItem> objects,
        IEnumerable<string> destroyed,
        IEnumerable<KeyValuePair<string, string>> playerTeams,
        ulong? randomState = null);
}
