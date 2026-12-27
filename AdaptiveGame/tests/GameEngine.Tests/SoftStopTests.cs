using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Runtime;
using GameEngine.Serialization;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Реализовать softStop сервера»: игра перестаёт принимать команды
/// только после опустошения очереди; GameHost.SoftStop дожимает очередь тиками.
/// </summary>
public sealed class SoftStopTests
{
    private static GameBuildResult Build(InMemoryGameEventSink events) =>
        new GameBuilder("softstop", AdapterFactoryBuilder.Create(), events)
            .WithTeam("red")
            .WithTeam("blue")
            .WithObjectType("ship", type => type
                .Property("Position", Vector2.Zero)
                .Property("Velocity", new Vector2(1, 0))
                .Property("Fuel", 100)
                .Property("MaxFuel", 100)
                .Capability("Movement", (context, item, _) =>
                    new MoveCommand(context.Adapters, item, context.Events)))
            .WithInitialObject(
                "ship-1",
                "ship",
                new Dictionary<string, object?> { ["Team"] = "red" })
            .BuildAndStart();

    [Fact]
    public void Soft_stop_keeps_accepting_commands_until_queue_drained()
    {
        var events = new InMemoryGameEventSink();
        var game = Build(events);

        game.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "soft-1");
        game.Session.RequestSoftStop();

        Assert.True(game.Session.IsSoftStopRequested);
        Assert.Equal(GameStatus.Running, game.World.Status);

        // Очередь ещё не пуста: команды принимаются.
        var late = game.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "soft-2");
        Assert.True(late.Accepted);

        game.Session.Tick();
        Assert.Equal(GameStatus.Running, game.World.Status);

        game.Session.Tick();
        Assert.Equal(GameStatus.Stopped, game.World.Status);

        Assert.Contains(events.Events, e => e.Type == "GameSoftStopped");

        // После остановки новые команды отклоняются.
        var after = game.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "soft-3");
        Assert.False(after.Accepted);
        Assert.Equal(EnqueueStatus.RejectedNotRunning, after.Status);
    }

    [Fact]
    public void Soft_stop_preserves_state_for_snapshot()
    {
        var events = new InMemoryGameEventSink();
        var game = Build(events);
        var ship = game.World.Find("ship-1")!;

        game.Session.RequestSoftStop();

        while (game.World.Status == GameStatus.Running)
        {
            game.Session.Tick();
        }

        Assert.Equal(GameStatus.Stopped, game.World.Status);
        Assert.NotNull(game.World.Find("ship-1"));
        Assert.True(((GameItem)ship).HasProperty("Position"));
    }

    [Fact]
    public void Host_soft_stop_drains_queue()
    {
        var events = new InMemoryGameEventSink();
        var host = new GameHost(Build(events));

        host.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "host-1");
        host.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "host-2");

        host.SoftStop();

        Assert.Equal(GameStatus.Stopped, host.Session.World.Status);
        Assert.Equal(0, host.Session.Queue.Count);
    }

    [Fact]
    public void Soft_stop_requires_running_game()
    {
        var events = new InMemoryGameEventSink();
        var game = Build(events);
        game.Session.Stop();

        Assert.Throws<InvalidOperationException>(() => game.Session.RequestSoftStop());
    }
}
