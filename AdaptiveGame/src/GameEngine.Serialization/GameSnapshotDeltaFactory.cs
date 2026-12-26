using System.Text.Json;

namespace GameEngine.Serialization;

public static class GameSnapshotDeltaFactory
{
    public static GameSnapshotDelta Create(GameSnapshot from, GameSnapshot to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        if (!string.Equals(from.GameId, to.GameId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Cannot create delta between games '{from.GameId}' and '{to.GameId}'.");
        }

        if (to.Sequence < from.Sequence)
        {
            throw new InvalidOperationException(
                $"Cannot create delta backwards: base sequence {from.Sequence}, target {to.Sequence}.");
        }

        var fromObjects = from.Objects.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var toObjects = to.Objects.ToDictionary(item => item.Id, StringComparer.Ordinal);

        var added = toObjects.Values
            .Where(item => !fromObjects.ContainsKey(item.Id))
            .ToArray();

        var removed = fromObjects.Keys
            .Where(id => !toObjects.ContainsKey(id))
            .ToArray();

        var changed = toObjects.Values
            .Where(item => fromObjects.TryGetValue(item.Id, out var previous) &&
                           !PropertiesEqual(previous.Properties, item.Properties))
            .ToArray();

        return new GameSnapshotDelta(
            GameSnapshotFactory.CurrentFormatVersion,
            to.GameId,
            from.GameDefinitionHash,
            to.GameDefinitionHash,
            from.Tick,
            to.Tick,
            from.Sequence,
            to.Sequence,
            to.Status,
            to.MatchmakingStatus,
            to.Mode,
            to.WinnerTeam,
            to.CurrentScopeId,
            to.Scopes,
            to.Rng,
            to.DestroyedObjectIds,
            to.PlayerTeams,
            to.KnownIdempotencyKeys,
            added,
            removed,
            changed,
            to.PendingCommands.OrderBy(command => command.Sequence).ToArray());
    }

    public static GameSnapshot Apply(GameSnapshotDelta delta, GameSnapshot baseSnapshot)
    {
        ArgumentNullException.ThrowIfNull(delta);
        ArgumentNullException.ThrowIfNull(baseSnapshot);

        if (!string.Equals(delta.GameId, baseSnapshot.GameId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Delta and snapshot belong to different games.");
        }

        if (!string.Equals(delta.BaseDefinitionHash, baseSnapshot.GameDefinitionHash, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Delta base definition hash does not match the snapshot.");
        }

        if (delta.BaseSequence != baseSnapshot.Sequence)
        {
            throw new InvalidOperationException(
                $"Delta base sequence {delta.BaseSequence} does not match snapshot sequence " +
                $"{baseSnapshot.Sequence}.");
        }

        var objects = baseSnapshot.Objects.ToDictionary(item => item.Id, StringComparer.Ordinal);

        foreach (var id in delta.RemovedObjectIds)
        {
            objects.Remove(id);
        }

        foreach (var item in delta.AddedObjects.Concat(delta.ChangedObjects))
        {
            objects[item.Id] = item;
        }

        return baseSnapshot with
        {
            GameDefinitionHash = delta.TargetDefinitionHash,
            Tick = delta.TargetTick,
            Sequence = delta.TargetSequence,
            Status = delta.TargetStatus,
            MatchmakingStatus = delta.TargetMatchmakingStatus,
            Mode = delta.TargetMode,
            WinnerTeam = delta.TargetWinnerTeam,
            CurrentScopeId = delta.TargetCurrentScopeId,
            Scopes = delta.TargetScopes,
            Rng = delta.TargetRng,
            DestroyedObjectIds = delta.TargetDestroyedObjectIds,
            PlayerTeams = delta.TargetPlayerTeams,
            KnownIdempotencyKeys = delta.TargetKnownIdempotencyKeys,
            Objects = objects.Values.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray(),
            PendingCommands = delta.PendingCommands
                .OrderBy(command => command.Sequence)
                .ToArray(),
            CapturedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private static bool PropertiesEqual(
        IReadOnlyDictionary<string, object?> left,
        IReadOnlyDictionary<string, object?> right)
    {
        var leftJson = JsonSerializer.Serialize(left, SnapshotJson.Options);
        var rightJson = JsonSerializer.Serialize(right, SnapshotJson.Options);
        return string.Equals(leftJson, rightJson, StringComparison.Ordinal);
    }
}
