using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class AtomicStepTests
{
    private static readonly IReadOnlyDictionary<string, object?> Args =
        new Dictionary<string, object?> { ["objectId"] = "a" };

    [Fact]
    public void Rejected_dsl_step_discards_effects_and_keeps_rejection()
    {
        const string defaults = """
            game "League"
            command Move(u: Unit) {
                u.X = u.X + 1
                spawn "temp": Unit
                check false
            }
            capability "Movement" = Move
            """;
        const string source = """
            game "Sample"
            team Red
            object Unit { team: Red property X: Number = 0 }
            initial "a": Unit
            """;
        var log = new InMemoryGameEventSink();
        var game = new MatchLeague(new LeagueRules(defaults))
            .StartMatch(new DslCompiler(), source, AdapterFactoryBuilder.Create(), log);
        log.Clear();
        Assert.True(game.Session.Enqueue("Movement", Args).Accepted);
        Assert.IsType<CommandRejectedException>(game.Session.Tick().Error);
        Assert.Null(game.World.Find("temp"));
        Assert.Equal(0d, game.World.Find("a")!.Properties["X"]);
        Assert.Equal(0, game.World.Tick);
        Assert.Equal(0, game.World.Sequence);
        Assert.Equal("ActionRejected", Assert.Single(log.Events).Type);
    }

    [Fact]
    public void Rule_failure_discards_both_effects_and_next_success_publishes_in_order()
    {
        var log = new InMemoryGameEventSink();
        var fail = true;
        var game = new GameBuilder("sample", AdapterFactoryBuilder.Create(), log)
            .WithAtomicSteps()
            .WithTeam("Red")
            .WithObjectType("Unit", type => type
                .Property("Position", Vector2.Zero)
                .Property("Velocity", Vector2.UnitX)
                .Capability("Movement", (context, item, _) =>
                    new MoveForwardCommand(context.Adapters, item, context.Events)))
            .WithInitialObject("a", "Unit")
            .WithRule("check", context =>
            {
                context.Events.Publish(new GameEvent("Observed", "effect"));
                if (fail)
                {
                    throw new InvalidOperationException("reject");
                }
            })
            .BuildAndStart();
        log.Clear();
        Assert.True(game.Session.Enqueue("Movement", Args, "one").Accepted);
        Assert.True(game.Session.Enqueue("Movement", Args, "two").Accepted);
        Assert.IsType<GameRuleException>(game.Session.Tick().Error);
        Assert.Equal(Vector2.Zero, game.World.Find("a")!.Properties["Position"]);
        Assert.Equal(0, game.World.Tick);
        Assert.Equal(0, game.World.Sequence);
        Assert.Equal("RuleFailed", Assert.Single(log.Events).Type);

        fail = false;
        Assert.Null(game.Session.Tick().Error);
        Assert.Equal(Vector2.UnitX, game.World.Find("a")!.Properties["Position"]);
        Assert.Equal(1, game.World.Tick);
        Assert.Equal(2, game.World.Sequence);
        Assert.Equal(new[] { "RuleFailed", "ObjectMoved", "Observed", "TickCompleted" },
            log.Events.Select(e => e.Type));
    }

    [Fact]
    public void Rejected_factory_rolls_back_world_and_discards_its_event()
    {
        var log = new InMemoryGameEventSink();
        var game = new GameBuilder("sample", AdapterFactoryBuilder.Create(), log)
            .WithAtomicSteps()
            .WithTeam("Red")
            .WithObjectType("Unit", type => type.Property("X", 0)
                .Capability("Act", (context, item, _) =>
                {
                    ((IMutableGameItem)item).SetProperty("X", 42);
                    context.Events.Publish(new GameEvent("FactoryEffect", "effect"));
                    throw new CommandRejectedException("factory rejected");
                }))
            .WithInitialObject("a", "Unit")
            .BuildAndStart();
        log.Clear();
        Assert.True(game.Session.Enqueue("Act", Args).Accepted);
        var error = Assert.IsType<CommandRejectedException>(game.Session.Tick().Error);
        Assert.Equal("factory rejected", error.Message);
        Assert.Equal(0, game.World.Find("a")!.Properties["X"]);
        Assert.Equal(0, game.World.Tick);
        Assert.Equal(0, game.World.Sequence);
        Assert.Equal("ActionRejected", Assert.Single(log.Events).Type);
    }

    [Fact]
    public void Retry_publishes_only_successful_attempt()
    {
        var log = new InMemoryGameEventSink();
        var attempts = 0;
        var game = new GameBuilder("sample", AdapterFactoryBuilder.Create(), log)
            .WithAtomicSteps()
            .WithTeam("Red")
            .WithExceptionHandler(new ExceptionHandler().Register<InvalidOperationException>(new RetryStrategy(2)))
            .WithObjectType("Unit", type => type.Capability("Act", (context, _, _) =>
                new DelegateCommand(() =>
                {
                    context.Events.Publish(new GameEvent("Attempt", (++attempts).ToString()));
                    if (attempts == 1)
                    {
                        throw new InvalidOperationException("retry");
                    }
                })))
            .WithInitialObject("a", "Unit")
            .BuildAndStart();
        Assert.True(game.Session.Enqueue("Act", Args).Accepted);
        Assert.Null(game.Session.Tick().Error);
        Assert.Equal("2", Assert.Single(log.Events, e => e.Type == "Attempt").Message);
    }
}
