using GameEngine.Runtime;

namespace GameEngine.Serialization;

public enum DeltaApplyStatus
{
    Applied = 0,
    Duplicate = 1
}

public sealed class HotMigrationGapException : Exception
{
    public HotMigrationGapException(
        string message,
        long expectedSequence,
        long actualSequence,
        long deltaTargetSequence)
        : base(message)
    {
        ExpectedSequence = expectedSequence;
        ActualSequence = actualSequence;
        DeltaTargetSequence = deltaTargetSequence;
    }

    public long ExpectedSequence { get; }

    public long ActualSequence { get; }

    public long DeltaTargetSequence { get; }
}

/// <summary>
/// Replica, которая принимает snapshot, а затем поток delta.
/// Дубликаты игнорируются, разрыв sequence требует нового snapshot.
/// </summary>
public sealed class HotMigrationReplica
{
    private readonly HashSet<long> _appliedTargets = new();
    private GameSnapshot _snapshot;

    public HotMigrationReplica(GameSession session)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        _snapshot = GameSnapshotFactory.Capture(session);
    }

    public GameSession Session { get; }

    public GameSnapshot Snapshot => _snapshot;

    public long LastSequence => _snapshot.Sequence;

    public DeltaApplyStatus ApplyDelta(GameSnapshotDelta delta)
    {
        ArgumentNullException.ThrowIfNull(delta);

        if (!string.Equals(delta.GameId, _snapshot.GameId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Delta belongs to game '{delta.GameId}', not '{_snapshot.GameId}'.");
        }

        if (delta.TargetSequence <= _snapshot.Sequence)
        {
            if (_appliedTargets.Contains(delta.TargetSequence))
            {
                return DeltaApplyStatus.Duplicate;
            }

            throw new HotMigrationGapException(
                $"Delta target sequence {delta.TargetSequence} is older than the replica " +
                $"sequence {_snapshot.Sequence} and was not applied; request a full snapshot.",
                _snapshot.Sequence,
                delta.BaseSequence,
                delta.TargetSequence);
        }

        if (delta.BaseSequence != _snapshot.Sequence)
        {
            throw new HotMigrationGapException(
                $"Delta gap: replica sequence is {_snapshot.Sequence}, " +
                $"delta starts at {delta.BaseSequence}; request a full snapshot.",
                _snapshot.Sequence,
                delta.BaseSequence,
                delta.TargetSequence);
        }

        var next = GameSnapshotDeltaFactory.Apply(delta, _snapshot);
        SnapshotRestorer.Restore(next, Session, MigrationMode.Hot, MigrationOptions.Strict);

        _snapshot = next;
        _appliedTargets.Add(delta.TargetSequence);
        return DeltaApplyStatus.Applied;
    }

    public void ApplySnapshot(GameSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        SnapshotRestorer.Restore(snapshot, Session, MigrationMode.Hot, MigrationOptions.Strict);
        _snapshot = snapshot;
        _appliedTargets.Clear();
    }
}
