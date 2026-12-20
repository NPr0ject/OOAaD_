using System.Text.Json;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Http;
using GameEngine.Policies.SpaceArena;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class MovementPolicyTests
{
    private static string Source(string profile) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "games", $"movement-{profile}.game"));

    private static GameSession Build(string profile, IAdapterFactory adapters)
    {
        var compiled = new DslCompiler(MovementPolicies.Bindings).Compile(Source(profile));
        return new GameBuilder(profile, adapters, new InMemoryGameEventSink())
            .WithCompiledGame(compiled).BuildAndStart().Session;
    }

    [Theory]
    [InlineData("heading", typeof(IShip), 0, 4)]
    [InlineData("tracks", typeof(ITank), 6, 0)]
    public void File_selects_adapter_for_the_same_movement_step(string profile, Type contract, int x, int y)
    {
        var adapters = new RecordingAdapterFactory(AdapterFactoryBuilder.Create(typeof(IShip).Assembly));
        var session = Build(profile, adapters);
        Move(session, "step");
        Assert.Equal(contract, adapters.LastContract);
        Assert.Equal(1, adapters.Created);
        AssertPosition(session, x, y);
        var moved = Assert.Single(Assert.IsType<InMemoryGameEventSink>(session.Events).Events,
            e => e.Type == "ObjectMoved");
        Assert.Equal("red", moved.Data!["objectId"]);
        Assert.Equal(session.World.Find("red")!.Properties["Position"], moved.Data["position"]);
    }

    [Fact]
    public void Replacing_one_strategy_keeps_the_other_match_and_contract_intact()
    {
        var normal = Build("heading", AdapterFactoryBuilder.Create(typeof(IShip).Assembly));
        var registry = new PropertyStrategyRegistry();
        registry.RegisterFromAssembly(typeof(IShip).Assembly);
        registry.Register(PropertyKey.For<IShip>("Velocity"), new FixedVelocity());
        var other = Build("heading", new DispatchProxyAdapterFactory(new GameItemPropertyAccessor(registry)));

        Move(normal, "one");
        AssertPosition(normal, 0, 4);
        Move(other, "one");
        AssertPosition(other, 3, 0);
        Move(normal, "two");
        AssertPosition(normal, 0, 8);
        AssertPosition(other, 3, 0);
    }

    [Theory]
    [InlineData("Speed", "Missing", "Speed")]
    [InlineData("turns(1, 4)", "0", "Angle")]
    [InlineData("Angle: Angle", "Angle: Number", "Angle")]
    [InlineData("turns(1, 4)", "turns(1, 0)", "turns")]
    [InlineData("turns(1, 4)", "turns(0.5, 1)", "turns")]
    [InlineData("heading.v1", "unknown.v1", "unknown.v1")]
    [InlineData("on Unit", "on Missing", "Missing")]
    public void Invalid_policy_is_rejected_before_start(string from, string to, string expected)
    {
        var source = Source("heading").Replace(from, to, StringComparison.Ordinal);
        var error = Assert.Throws<DslValidationException>(() =>
            new DslCompiler(MovementPolicies.Bindings).Compile(source));
        Assert.Contains(expected, error.Message);
        Assert.True(error.Line > 0);
    }

    [Fact]
    public void Policy_must_be_explicitly_enabled_by_the_host()
    {
        Assert.Throws<DslValidationException>(() => new DslCompiler().Compile(Source("heading")));
    }

    [Fact]
    public void Http_restart_rebinds_the_policy_and_preserves_position()
    {
        var runtime = new GameHttpRuntime("session", Source("heading"));
        void Step(string key)
        {
            var args = new Dictionary<string, JsonElement> { ["objectId"] = JsonSerializer.SerializeToElement("red") };
            Assert.True(runtime.Enqueue(new CommandRequest("Movement", args, key)).Accepted);
            Assert.Null(runtime.Tick().Error);
        }

        Step("one");
        AssertPosition(runtime.Session, 0, 4);
        runtime.Restart();
        Step("two");
        AssertPosition(runtime.Session, 0, 8);
    }

    private static void Move(GameSession session, string key)
    {
        var args = new Dictionary<string, object?> { ["objectId"] = "red" };
        Assert.True(session.Enqueue("Movement", args, key).Accepted);
        var result = session.Tick();
        Assert.True(result.CommandExecuted);
        Assert.Null(result.Error);
    }

    private static void AssertPosition(GameSession session, int x, int y)
    {
        var properties = session.World.Find("red")!.Properties;
        Assert.False(properties.ContainsKey("Velocity"));
        var position = Assert.IsType<Vector2>(properties["Position"]);
        Assert.Equal(x, position.X, 9);
        Assert.Equal(y, position.Y, 9);
    }

    private sealed class FixedVelocity : ReadOnlyPropertyStrategy
    {
        public override object Read(IGameItem item, PropertyKey key) => new Vector2(3, 0);
    }
}
