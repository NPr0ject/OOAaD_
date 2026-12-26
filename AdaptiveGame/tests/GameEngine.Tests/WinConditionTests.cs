using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class WinConditionTests
{
    [Theory]
    [InlineData(null, " ", GameStatus.Finished, null)]
    [InlineData("red", "red", GameStatus.Finished, "red")]
    [InlineData("red", "Red", GameStatus.Running, null)]
    public void Default_checks_distinct_nonblank_teams_once(
        string? first, string? second, GameStatus status, string? winner)
    {
        var world = new GameWorld { Status = GameStatus.Running };
        world.Add(new GameItem("a", "unit", new Dictionary<string, object?> { ["Team"] = first }));
        world.Add(new GameItem("b", "unit", new Dictionary<string, object?> { ["Team"] = second }));
        world.Add(new GameItem("c", "unit"));
        var events = new InMemoryGameEventSink();
        var check = new CheckWinConditionCommand(world, world, events);
        check.Execute();
        check.Execute();
        Assert.Equal(status, world.Status);
        Assert.Equal(winner, world.WinnerTeam);
        Assert.Equal(status == GameStatus.Finished ? 1 : 0, events.Events.Count());
    }

    [Fact]
    public void Match_can_continue_after_one_team_remains_then_finish_in_a_draw()
    {
        var events = new InMemoryGameEventSink();
        var result = new GameBuilder("survival", AdapterFactoryBuilder.Create(), events)
            .WithTeam("red").WithTeam("blue")
            .WithObjectType("unit", _ => { })
            .WithInitialObject("a", "unit", new Dictionary<string, object?> { ["Team"] = "red" })
            .WithInitialObject("b", "unit", new Dictionary<string, object?> { ["Team"] = "blue" })
            .WithCapability("Remove", (ctx, item, _) =>
                new MarkDestroyedCommand(ctx.DestroyedObjects, item, ctx.Events))
            .WithWinCondition("empty-world", new EmptyWorldDraw())
            .WithAtomicSteps()
            .BuildAndStart();

        void Remove(string id)
        {
            Assert.True(result.Session.Enqueue("Remove",
                new Dictionary<string, object?> { ["objectId"] = id }).Accepted);
            Assert.True(result.Session.Tick().CommandExecuted);
        }

        Remove("a");
        Assert.Equal(GameStatus.Running, result.World.Status);
        Remove("b");
        Assert.Equal(GameStatus.Finished, result.World.Status);
        Assert.Null(result.World.WinnerTeam);
        Assert.Single(events.Events.Where(e => e.Type == "GameFinished"));
    }

    private sealed class EmptyWorldDraw : IWinCondition
    {
        public bool TryFinish(IEnumerable<IGameItem> alive, out string? winnerTeam)
        {
            winnerTeam = null;
            return !alive.Any();
        }
    }
}
