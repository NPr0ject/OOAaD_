using GameEngine.Abstractions;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Конструктор правил»: правило собирается декларативно (RuleSpec /
/// RuleBuilder) и применяется к миру без написания класса правила.
/// </summary>
public sealed class RuleBuilderTests
{
    private static GameRuleContext Context(
        GameWorld world,
        params (string Id, string Key, object? Value)[] properties)
    {
        // Все свойства принадлежат одному объекту: правило с referral без id
        // смотрит на целевой объект команды (properties[0].Id).
        var target = properties[0];
        var item = new GameItem(
            target.Id,
            "unit",
            properties.ToDictionary(p => p.Key, p => p.Value));

        world.Add(item);

        return new GameRuleContext(
            world,
            GameEngine.IoC.GameScopes.New(),
            Adapters.AdapterFactoryBuilder.Create(),
            new InMemoryGameEventSink(),
            new CommandEnvelope(
                1,
                "scope",
                "Movement",
                new Dictionary<string, object?> { ["objectId"] = target.Id },
                "k1"));
    }

    [Fact]
    public void Assert_rule_passes_when_condition_holds()
    {
        var world = new GameWorld();
        var rule = RuleBuilder.Named("fuel-positive")
            .Property("Fuel")
            .AtLeast(1)
            .Build();
        var context = Context(world, ("ship-1", "Fuel", 10d));

        rule.Apply(context);
    }

    [Fact]
    public void Assert_rule_rejects_when_condition_fails()
    {
        var world = new GameWorld();
        var rule = RuleBuilder.Named("fuel-positive")
            .Property("Fuel")
            .AtLeast(5)
            .Message("Not enough fuel to act.")
            .Build();
        var context = Context(world, ("ship-1", "Fuel", 1d));

        var error = Assert.Throws<CommandRejectedException>(() => rule.Apply(context));
        Assert.Contains("Not enough fuel", error.Message);
    }

    [Fact]
    public void Deny_rule_rejects_when_condition_holds()
    {
        var world = new GameWorld();
        var rule = RuleBuilder.Named("no-friendly-fire")
            .Deny()
            .PropertyOf("ship-1", "Team")
            .EqualTo(0)
            .Build();
        var context = Context(world, ("ship-1", "Team", 0d));

        Assert.Throws<CommandRejectedException>(() => rule.Apply(context));
    }

    [Fact]
    public void AliveCount_and_tick_conditions_work()
    {
        var world = new GameWorld();
        world.Add(new GameItem("a", "unit"));
        world.Add(new GameItem("b", "unit"));
        world.Add(new GameItem("c", "obstacle"));
        world.MarkDestroyed("b");
        world.Tick = 5;

        var aliveRule = RuleBuilder.Named("enemies-left")
            .AliveCount("unit")
            .EqualTo(1)
            .Build();
        var tickRule = RuleBuilder.Named("after-five")
            .Tick()
            .AtLeast(5)
            .Build();

        var context = new GameRuleContext(
            world,
            GameEngine.IoC.GameScopes.New(),
            Adapters.AdapterFactoryBuilder.Create(),
            new InMemoryGameEventSink(),
            command: null);

        aliveRule.Apply(context);
        tickRule.Apply(context);
    }

    [Fact]
    public void Multiple_conditions_must_all_hold()
    {
        var world = new GameWorld();
        var rule = RuleBuilder.Named("move-guard")
            .Property("Fuel")
            .AtLeast(1)
            .Property("Health")
            .GreaterThan(0)
            .Build();
        var context = Context(world, ("ship-1", "Fuel", 3d), ("ship-1", "Health", 2d));

        rule.Apply(context);
    }

    [Fact]
    public void Compose_requires_conditions_and_unique_names_in_engine()
    {
        var world = new GameWorld();
        var engine = new RuleEngine();
        var rule = RuleBuilder.Named("first").Tick().AtLeast(0).Build();

        Assert.True(engine.Add(rule));
        Assert.False(engine.Add(RuleBuilder.Named("first").Tick().AtLeast(0).Build()));

        Assert.Throws<ArgumentException>(() =>
            RuleComposer.Compose(new RuleSpec("empty", Array.Empty<RuleConditionSpec>())));
    }

    [Fact]
    public void Rule_can_target_property_of_specific_object()
    {
        var world = new GameWorld();
        var rule = RuleBuilder.Named("boss-alive")
            .PropertyOf("boss", "Health")
            .GreaterThan(0)
            .Build();

        world.Add(new GameItem("ship-1", "unit", new Dictionary<string, object?> { ["Fuel"] = 1d }));
        world.Add(new GameItem("boss", "unit", new Dictionary<string, object?> { ["Health"] = 10d }));
        var context = new GameRuleContext(
            world,
            GameEngine.IoC.GameScopes.New(),
            Adapters.AdapterFactoryBuilder.Create(),
            new InMemoryGameEventSink(),
            new CommandEnvelope(
                1,
                "scope",
                "Movement",
                new Dictionary<string, object?> { ["objectId"] = "ship-1" },
                "k1"));

        rule.Apply(context);
    }
}
