using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Policies.SpaceArena;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class ManeuverTests
{
    [Fact]
    public void Third_step_uses_new_direction_and_reverse_is_local_to_this_profile()
    {
        var compiler = new DslCompiler(MovementPolicies.Bindings);
        GameBuildResult Start(string profile)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "games", $"movement-{profile}.game");
            return new GameBuilder(profile, AdapterFactoryBuilder.Create(typeof(IReversible).Assembly),
                new InMemoryGameEventSink()).WithCompiledGame(compiler.CompileFile(path)).BuildAndStart();
        }

        var original = Start("free");
        var extended = Start("maneuver");
        var args = new Dictionary<string, object?> { ["objectId"] = "red" };
        foreach (var game in new[] { original, extended })
        {
            Assert.True(game.Session.Enqueue("Movement", args).Accepted);
            Assert.Null(game.Session.Tick().Error);
            Assert.Equal(1, game.World.Tick);
        }

        Assert.Equal(Vector2.UnitX, original.World.Find("red")!.Properties["Position"]);
        Assert.DoesNotContain(original.Definition.Capabilities, c => c.Key == "ReverseMotion");
        var properties = extended.World.Find("red")!.Properties;
        Assert.Equal(new Vector2(2, 1), properties["Position"]);
        Assert.Equal(new Vector2(0, 1), properties["Velocity"]);

        Assert.True(extended.Session.Enqueue("ReverseMotion", args).Accepted);
        Assert.Null(extended.Session.Tick().Error);
        Assert.Equal(new Vector2(0, -1), properties["Velocity"]);
        Assert.Equal(new Vector2(2, 1), properties["Position"]);
    }
}
