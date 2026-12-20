using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.IoC;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class MatchIsolationTests
{
    [Theory]
    [InlineData("paid", "free")]
    [InlineData("free", "paid")]
    public void Movement_and_duplicate_keys_are_local_to_each_match(string first, string second)
    {
        var compiler = new DslCompiler();
        var adapters = AdapterFactoryBuilder.Create();
        var previousScope = GameScopes.Current;
        var matches = new[] { first, second }.ToDictionary(profile => profile, profile =>
        {
            var path = Path.Combine(AppContext.BaseDirectory, "games", $"movement-{profile}.game");
            return new GameBuilder(profile, adapters, new InMemoryGameEventSink())
                .WithCompiledGame(compiler.CompileFile(path))
                .BuildAndStart();
        });

        var paid = matches["paid"];
        var free = matches["free"];
        Assert.NotEqual(paid.Scope.Id, free.Scope.Id);
        Assert.Same(previousScope, GameScopes.Current);

        var args = new Dictionary<string, object?> { ["objectId"] = "red" };
        foreach (var key in new[] { "move-1", "move-2" })
        {
            foreach (var game in matches.Values)
            {
                var result = game.Session.Enqueue("Movement", args, key);
                Assert.True(result.Accepted);
                Assert.Equal(game.Scope.Id, result.Envelope!.ScopeId);
            }

            var paidTick = paid.Session.Tick();
            Assert.Same(previousScope, GameScopes.Current);
            Assert.Equal(key, paidTick.Envelope!.IdempotencyKey);
            if (key == "move-1")
            {
                Assert.Null(paidTick.Error);
            }
            else
            {
                Assert.IsType<CommandRejectedException>(paidTick.Error);
            }

            Assert.Equal(1, free.Session.Queue.Count);
            var freeTick = free.Session.Tick();
            Assert.Same(previousScope, GameScopes.Current);
            Assert.Equal(key, freeTick.Envelope!.IdempotencyKey);
            Assert.Null(freeTick.Error);
        }

        foreach (var game in matches.Values)
        {
            var duplicate = game.Session.Enqueue("Movement", args, "move-1");
            Assert.Equal(EnqueueStatus.RejectedDuplicate, duplicate.Status);
            Assert.False(game.Session.Tick().CommandExecuted);
            var blue = game.World.Find("blue")!;
            Assert.Equal("Blue", blue.Properties["Team"]);
            Assert.Equal(new Vector2(5, 0), blue.Properties["Position"]);
            Assert.Equal(1d, blue.Properties["Fuel"]);
        }

        AssertState(paid, 1, 0);
        AssertState(free, 2, 1);
    }

    private static void AssertState(GameBuildResult game, int steps, double fuel)
    {
        var red = game.World.Find("red")!;
        Assert.Equal("Red", red.Properties["Team"]);
        Assert.Equal(new Vector2(steps, 0), red.Properties["Position"]);
        Assert.Equal(fuel, red.Properties["Fuel"]);
        Assert.Equal(steps, game.World.Tick);
        var events = Assert.IsType<InMemoryGameEventSink>(game.Session.Events);
        Assert.Equal(2 - steps, events.Events.Count(e => e.Type == "ActionRejected"));
    }
}
