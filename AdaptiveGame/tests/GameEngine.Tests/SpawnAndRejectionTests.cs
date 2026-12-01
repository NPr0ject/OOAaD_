using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Policies.SpaceArena;
using Xunit;

namespace GameEngine.Tests;

public sealed class SpawnAndRejectionTests
{
    [Fact]
    public void Spawn_commands_add_objects_and_publish_events()
    {
        var events = new InMemoryGameEventSink();
        var world = new GameWorld();

        new SpawnShipCommand(
            world,
            () => new GameItem("ship-1", "ship"),
            events).Execute();

        new SpawnMeteorCommand(
            world,
            () => new GameItem("meteor-1", "meteor"),
            events).Execute();

        new CallFuelTruckCommand(
            world,
            () => new GameItem("truck-1", "fuel-truck"),
            events).Execute();

        Assert.NotNull(world.Find("ship-1"));
        Assert.NotNull(world.Find("meteor-1"));
        Assert.NotNull(world.Find("truck-1"));
        Assert.Contains(events.Events, e => e.Type == "ShipSpawned");
        Assert.Contains(events.Events, e => e.Type == "MeteorSpawned");
        Assert.Contains(events.Events, e => e.Type == "FuelTruckArrived");
    }

    [Fact]
    public void CheckPosition_rejects_object_outside_bounds()
    {
        var adapters = AdapterFactoryBuilder.Create();
        var item = new GameItem(
            "ship-1",
            "ship",
            new Dictionary<string, object?>
            {
                ["Position"] = new Vector2(100, 100),
                ["Velocity"] = Vector2.Zero
            });

        var command = new CheckPositionCommand(
            adapters,
            item,
            new Vector2(0, 0),
            new Vector2(10, 10));

        Assert.Throws<CommandRejectedException>(() => command.Execute());
    }

    [Fact]
    public void Reject_action_publishes_rejection()
    {
        var events = new InMemoryGameEventSink();

        new RejectActionCommand(events, "shoot", "no ammo").Execute();

        Assert.Contains(events.Events, e =>
            e.Type == "ActionRejected" &&
            e.Message.Contains("no ammo", StringComparison.Ordinal));
    }

    [Fact]
    public void Macro_preserves_command_rejected_exception()
    {
        var item = new GameItem(
            "ship-1",
            "ship",
            new Dictionary<string, object?>
            {
                ["Position"] = Vector2.Zero,
                ["Velocity"] = Vector2.UnitX,
                ["Fuel"] = 0,
                ["MaxFuel"] = 10
            });

        var command = new MoveCommand(
            AdapterFactoryBuilder.Create(),
            item,
            new InMemoryGameEventSink());

        Assert.Throws<CommandRejectedException>(() => command.Execute());
    }
}
