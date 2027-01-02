using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Runtime;
using GameEngine.Server;
using Xunit;

namespace GameEngine.Tests;

/// <summary>Ограниченная очередь воркера: Reject/Wait, счётчики, пик и резервирование.</summary>
public sealed class WorkerQueueTests
{
    private static GameBuildResult BuildGame(string id)
    {
        var events = new InMemoryGameEventSink();
        return new GameBuilder(id, AdapterFactoryBuilder.Create(), events)
            .WithTeam("Red")
            .WithObjectType("Unit", type => type
                .Capability("Act", (_, _, _) => new NullCommand()))
            .WithInitialObject("a", "Unit")
            .BuildAndStart();
    }

    [Fact]
    public void Reject_policy_rejects_when_capacity_is_exhausted_and_tracks_stats()
    {
        var queue = new WorkerCommandQueue(new WorkerQueueOptions(
            Capacity: 1, OverflowPolicy: WorkerQueueOverflowPolicy.Reject, EnqueueTimeoutMilliseconds: 50));
        var first = queue.Reserve("game-1");
        first.Commit();

        Assert.Throws<WorkerQueueFullException>(() => queue.Reserve("game-2"));
        var snapshot = queue.Snapshot();
        Assert.Equal(1, snapshot.Depth);
        Assert.Equal(1, snapshot.Enqueued);
        Assert.Equal(1, snapshot.Rejected);
        Assert.Equal(1, snapshot.PeakDepth);

        Assert.True(queue.TryTake(out var item));
        Assert.Equal("game-1", item.GameId);
        item.Ticket.Complete();
        Assert.Equal(0, queue.Depth);
        Assert.Equal(1, queue.Snapshot().Completed);
    }

    [Fact]
    public async Task Wait_policy_reserves_after_a_slot_is_released()
    {
        var queue = new WorkerCommandQueue(new WorkerQueueOptions(
            Capacity: 1, OverflowPolicy: WorkerQueueOverflowPolicy.Wait, EnqueueTimeoutMilliseconds: 2000));
        var first = queue.Reserve("game-1");
        first.Commit();

        var waiting = Task.Run(() => queue.Reserve("game-2"));
        await Task.Delay(50);
        Assert.False(waiting.IsCompleted);
        Assert.True(queue.TryTake(out var item));
        item.Ticket.Complete();
        var second = await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        second.Cancel();
        Assert.Equal(0, queue.Depth);
    }

    [Fact]
    public void Server_reserves_worker_queue_slot_before_accepting_command()
    {
        var server = new GameServer(
            new HashGameRouter(1),
            queueOptions: new WorkerQueueOptions(
                Capacity: 1, OverflowPolicy: WorkerQueueOverflowPolicy.Reject, EnqueueTimeoutMilliseconds: 50));
        server.Attach(BuildGame("queue-game"));
        Assert.True(server.TryReserveCommandSlot("queue-game", out var first));
        server.CommitCommandSlot("queue-game", first);
        Assert.False(server.TryReserveCommandSlot("queue-game", out _));
        Assert.Equal(1, server.QueueSnapshot(0).Rejected);
    }
}
