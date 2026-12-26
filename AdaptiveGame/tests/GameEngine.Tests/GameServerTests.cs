using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Runtime;
using GameEngine.Serialization;
using GameEngine.Server;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Архитектура сервера / многопоточность»: N воркеров-потоков,
/// маршрутизация игр по hash(gameId), soft stop / stop now / pause / resume /
/// restart. Игра-актор всегда тикается на потоке своего воркера с явной
/// установкой scope.
/// </summary>
public sealed class GameServerTests
{
    private static GameBuildResult BuildGame(string id, InMemoryGameEventSink events)
    {
        var game = new GameBuilder(id, AdapterFactoryBuilder.Create(), events)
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

        return game;
    }

    [Fact]
    public void Router_spreads_games_and_is_deterministic()
    {
        var router = new HashGameRouter(4);
        var first = router.Route("alpha");
        var same = router.Route("alpha");

        Assert.Equal(first, same);
        Assert.All(
            new[] { "a", "b", "c", "d", "e", "f", "g", "h" }
                .Select(router.Route)
                .ToArray(),
            route => Assert.InRange(route, 0, 3));
    }

    [Fact]
    public void Attach_dispatches_and_worker_executes_tick()
    {
        var events = new InMemoryGameEventSink();
        var server = new GameServer(new HashGameRouter(2));
        server.UseRestartFactory((_, game, _) => game);
        server.Start();

        var game = BuildGame("worker-game", events);
        server.Attach(game);
        game.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "srv-1");

        // dispatch воркеру: тик выполняется на потоке воркера.
        Assert.True(SpinUntil(() => game.World.Tick >= 1, TimeSpan.FromSeconds(5)));

        server.StopNow();
        Assert.Equal(ServerState.Stopped, server.State);
    }

    [Fact]
    public void SoftStop_drains_queues_and_games_stop()
    {
        var events = new InMemoryGameEventSink();
        var server = new GameServer(new HashGameRouter(2));
        server.Start();

        var first = BuildGame("soft-1", events);
        var second = BuildGame("soft-2", events);
        server.Attach(first);
        server.Attach(second);

        first.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "s1");
        second.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "s2");

        server.SoftStop();

        Assert.Equal(ServerState.Stopped, server.State);
        Assert.Equal(GameStatus.Stopped, first.World.Status);
        Assert.Equal(GameStatus.Stopped, second.World.Status);
        Assert.Equal(1, first.World.Tick);
        Assert.Equal(1, second.World.Tick);
    }

    [Fact]
    public void Pause_and_resume_preserve_state()
    {
        var events = new InMemoryGameEventSink();
        var server = new GameServer(new HashGameRouter(1));
        server.Start();

        var game = BuildGame("pause-1", events);
        server.Attach(game);
        game.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "p1");
        SpinUntil(() => game.World.Tick >= 1, TimeSpan.FromSeconds(5));

        server.Pause();
        Assert.Equal(ServerState.Paused, server.State);
        Assert.Equal(GameStatus.Paused, game.World.Status);

        server.Resume();
        Assert.Equal(ServerState.Running, server.State);
        Assert.Equal(GameStatus.Running, game.World.Status);

        server.StopNow();
    }

    [Fact]
    public void Restart_restores_game_from_snapshot_and_continues()
    {
        var events = new InMemoryGameEventSink();
        var server = new GameServer(new HashGameRouter(1));
        var restarted = false;
        server.UseRestartFactory((_, game, gameId) =>
        {
            restarted = true;
            return BuildGame(gameId, events);
        });
        server.Start();

        var game = BuildGame("restart-1", events);
        server.Attach(game);
        game.Session.Enqueue("Movement", new Dictionary<string, object?> { ["objectId"] = "ship-1" }, "r1");
        SpinUntil(() => game.World.Tick >= 1, TimeSpan.FromSeconds(5));

        var tickBefore = game.World.Tick;
        var snapshot = game.Session.Snapshot();
        game.Session.Stop();

        var replacement = server.Restart("restart-1", snapshot);

        Assert.True(restarted);
        Assert.NotSame(game, replacement);
        Assert.Equal(tickBefore, replacement.World.Tick);
        Assert.Equal(tickBefore, replacement.World.Sequence);
        Assert.Equal(GameStatus.Running, replacement.World.Status);
        Assert.Same(replacement, server.Find("restart-1"));

        server.StopNow();
    }

    [Fact]
    public void Server_requires_start_before_attach_dispatch()
    {
        var events = new InMemoryGameEventSink();
        var server = new GameServer(new HashGameRouter(1));
        var game = BuildGame("cold-game", events);

        // Attach до Start: игра зарегистрирована, dispatch не выполняется.
        server.Attach(game);
        Assert.Equal(1, server.GameCount);
        Assert.Contains("cold-game", server.GameIds);

        server.Start();
        server.StopNow();
    }

    private static bool SpinUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(10);
        }

        return condition();
    }
}
