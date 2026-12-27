using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class RuntimeLifecycleTests
{
    private const string Dsl = """
        game "lifecycle"
        team Team1
        object Ship {
            team: Team1
            property Position: Vector2 = (0, 0)
        }
        command Movement(ship: Ship, delta: Vector2 = (1, 0)) {
            ship.Position = ship.Position + delta
        }
        initial "ship-1": Ship
        capability "Movement" = Movement
        """;

    private static GameBuildResult Build()
    {
        var compiled = new DslCompiler().Compile(Dsl);
        return new GameBuilder(
                compiled.Definition.Id,
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled)
            .BuildAndStart();
    }

    [Fact]
    public void Paused_game_rejects_commands_and_resumes_without_losing_state()
    {
        var game = Build();
        var initialPosition = game.World.Find("ship-1")!.Properties["Position"];

        game.Session.Pause();
        Assert.Equal(GameStatus.Paused, game.World.Status);

        var rejected = game.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?> { ["objectId"] = "ship-1" });
        Assert.Equal(EnqueueStatus.RejectedNotRunning, rejected.Status);
        Assert.False(game.Session.Tick().CommandExecuted);

        game.Session.Resume();
        Assert.Equal(GameStatus.Running, game.World.Status);
        Assert.Equal(initialPosition, game.World.Find("ship-1")!.Properties["Position"]);

        var accepted = game.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?> { ["objectId"] = "ship-1" });
        Assert.True(accepted.Accepted);
        Assert.True(game.Session.Tick().CommandExecuted);

        Assert.Equal(
            new Vector2(1, 0),
            game.World.Find("ship-1")!.Properties["Position"]);
    }

    [Fact]
    public void Stop_keeps_state_and_requires_explicit_restart()
    {
        var game = Build();
        game.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?> { ["objectId"] = "ship-1" });
        game.Session.Tick();

        game.Session.Stop();

        Assert.Equal(GameStatus.Stopped, game.World.Status);
        Assert.Equal(new Vector2(1, 0), game.World.Find("ship-1")!.Properties["Position"]);
        Assert.Equal(
            EnqueueStatus.RejectedNotRunning,
            game.Session.Enqueue(
                "Movement",
                new Dictionary<string, object?> { ["objectId"] = "ship-1" }).Status);
        Assert.Throws<InvalidOperationException>(() => game.Session.Start());
    }

    [Fact]
    public void Start_cannot_run_initialization_twice()
    {
        var game = Build();
        Assert.Throws<InvalidOperationException>(() => game.Session.Start());
    }
}
