using GameEngine.Abstractions;
using GameEngine.Runtime;

namespace GameEngine.Serialization;

public enum MigrationMode
{
    Cold = 0,
    Hot = 1
}

public static class SnapshotRestorer
{
    public static void Restore(
        GameSnapshot snapshot,
        GameSession session,
        MigrationMode mode = MigrationMode.Cold,
        MigrationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(session);

        Require.That(snapshot.FormatVersion == GameSnapshotFactory.CurrentFormatVersion,
            () => new NotSupportedException(
                $"Snapshot format {snapshot.FormatVersion} is not supported. " +
                $"Expected {GameSnapshotFactory.CurrentFormatVersion}."));

        MigrationCompatibility.EnsureCompatible(snapshot, session.Definition, mode, options);

        GameIdentity.RequireMatch(snapshot.GameId, session.Definition.Id,
            () => $"Snapshot belongs to game '{snapshot.GameId}', not '{session.Definition.Id}'.");

        Require.That(session.World is GameWorld,
            () => new NotSupportedException(
                $"Snapshot restore requires {nameof(GameWorld)}, got '{session.World.GetType().FullName}'."));

        // Проверка статуса — только через узкий контракт состояния (ISP).
        var world = (GameWorld)session.World;
        IGameState state = world;

        // Target can be built with Build() without Start(). Cold migration must
        // recreate capability registrations before queued commands are resolved.
        InitializationSteps[session.IsInitialized](session, state);

        var objects = snapshot.Objects
            .Select(item => CreateGameItem(item, session.Definition))
            .ToArray();

        world.RestoreState(
            Enum.Parse<GameStatus>(snapshot.Status, ignoreCase: true),
            Enum.Parse<MatchmakingStatus>(snapshot.MatchmakingStatus, ignoreCase: true),
            snapshot.Mode,
            snapshot.WinnerTeam,
            snapshot.Tick,
            snapshot.Sequence,
            objects,
            snapshot.DestroyedObjectIds,
            snapshot.PlayerTeams,
            snapshot.Rng?.State);

        session.Queue.Restore(
            snapshot.PendingCommands.Select(ToEnvelope).ToArray(),
            snapshot.Sequence,
            snapshot.KnownIdempotencyKeys);
        session.MarkInitialized();
        session.SynchronizeMetrics();
    }

    /// <summary>
    /// Инициализация целевой сессии перед восстановлением: неинициализированная
    /// сессия стартует, уже инициализированная остаётся как есть.
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Action<GameSession, IGameState>> InitializationSteps =
        new Dictionary<bool, Action<GameSession, IGameState>>
        {
            // Сессия уже инициализирована: повторный Start не требуется.
            [true] = (_, _) => { },

            // Target can be built with Build() without Start(). Cold migration must
            // recreate capability registrations before queued commands are resolved.
            [false] = (session, state) =>
            {
                Require.That(state.Status is GameStatus.Created or GameStatus.Lobby,
                    () => new InvalidOperationException(
                        $"Cannot initialize target session with status {state.Status}."));
                session.Start();
            },
        };

    private static GameItem CreateGameItem(
        GameItemSnapshot snapshot,
        GameDefinition definition)
    {
        var properties = new Dictionary<string, object?>(
            snapshot.Properties,
            StringComparer.OrdinalIgnoreCase);

        var type = definition.ObjectTypes.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, snapshot.Type, StringComparison.OrdinalIgnoreCase));

        foreach (var property in type?.Properties ?? Enumerable.Empty<PropertyDefinition>())
        {
            properties.TryAdd(property.Name, property.DefaultValue);
        }

        return new GameItem(
            snapshot.Id,
            snapshot.Type,
            properties,
            StringComparer.OrdinalIgnoreCase);
    }

    private static CommandEnvelope ToEnvelope(CommandEnvelopeSnapshot snapshot) =>
        new(
            snapshot.Sequence,
            snapshot.ScopeId,
            snapshot.CommandKey,
            snapshot.Arguments,
            snapshot.IdempotencyKey);
}

public static class GameMigrator
{
    /// <summary>Cold migration: target session is freshly built from the same definition.</summary>
    public static void Cold(GameSnapshot snapshot, GameBuildResult target) =>
        SnapshotRestorer.Restore(snapshot, target.Session, MigrationMode.Cold, MigrationOptions.Strict);

    /// <summary>
    /// Cold migration with an explicitly compatible additive definition change:
    /// target may add new object properties, but cannot remove snapshot properties.
    /// </summary>
    public static void ColdAdditive(GameSnapshot snapshot, GameBuildResult target) =>
        SnapshotRestorer.Restore(snapshot, target.Session, MigrationMode.Cold, MigrationOptions.AllowAdditive);

    /// <summary>Hot migration: apply snapshot to an already running session without rebuilding it.</summary>
    public static void Hot(GameSnapshot snapshot, GameSession target) =>
        SnapshotRestorer.Restore(snapshot, target, MigrationMode.Hot, MigrationOptions.Strict);
}
