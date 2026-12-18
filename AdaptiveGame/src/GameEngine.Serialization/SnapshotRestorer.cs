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

        if (snapshot.FormatVersion != GameSnapshotFactory.CurrentFormatVersion)
        {
            throw new NotSupportedException(
                $"Snapshot format {snapshot.FormatVersion} is not supported. " +
                $"Expected {GameSnapshotFactory.CurrentFormatVersion}.");
        }

        MigrationCompatibility.EnsureCompatible(snapshot, session.Definition, mode, options);

        if (!string.Equals(snapshot.GameId, session.Definition.Id, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Snapshot belongs to game '{snapshot.GameId}', not '{session.Definition.Id}'.");
        }

        if (session.World is not GameWorld world)
        {
            throw new NotSupportedException(
                $"Snapshot restore requires {nameof(GameWorld)}, got '{session.World.GetType().FullName}'.");
        }

        // Проверка статуса — только через узкий контракт состояния (ISP).
        IGameState state = world;

        // Target can be built with Build() without Start(). Cold migration must
        // recreate capability registrations before queued commands are resolved.
        if (!session.IsInitialized)
        {
            if (state.Status is not (GameStatus.Created or GameStatus.Lobby))
            {
                throw new InvalidOperationException(
                    $"Cannot initialize target session with status {state.Status}.");
            }

            session.Start();
        }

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

    private static GameItem CreateGameItem(
        GameItemSnapshot snapshot,
        GameDefinition definition)
    {
        var properties = new Dictionary<string, object?>(
            snapshot.Properties,
            StringComparer.OrdinalIgnoreCase);

        var type = definition.ObjectTypes.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, snapshot.Type, StringComparison.OrdinalIgnoreCase));

        if (type is not null)
        {
            foreach (var property in type.Properties)
            {
                if (!properties.ContainsKey(property.Name))
                {
                    properties[property.Name] = property.DefaultValue;
                }
            }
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
