using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Изменение velocity?» (последняя страница): семейство
/// Start/Change/End для движения, управляемого скоростью.
/// </summary>
public sealed class VelocityControlTests
{
    private static (IAdapterFactory Adapters, GameItem Item, InMemoryGameEventSink Events) Item(
        Vector2 velocity = default,
        bool moving = false)
    {
        var item = new GameItem("obj-1", "unit", new Dictionary<string, object?>
        {
            ["Velocity"] = velocity,
            ["IsMoving"] = moving
        });
        return (AdapterFactoryBuilder.Create(), item, new InMemoryGameEventSink());
    }

    [Fact]
    public void Start_sets_velocity_and_marks_moving()
    {
        var (adapters, item, events) = Item();

        new StartMovementCommand(adapters, item, events, new Vector2(2, 3)).Execute();

        Assert.Equal(new Vector2(2, 3), item.Properties["Velocity"]);
        Assert.Equal(true, item.Properties["IsMoving"]);
        Assert.Contains(events.Events, e => e.Type == "MovementStarted");
    }

    [Fact]
    public void Start_on_moving_object_is_rejected()
    {
        var (adapters, item, events) = Item(moving: true);

        Assert.Throws<CommandRejectedException>(() =>
            new StartMovementCommand(adapters, item, events, Vector2.UnitX).Execute());
    }

    [Fact]
    public void Change_updates_velocity_only_while_moving()
    {
        var (adapters, item, events) = Item(velocity: Vector2.UnitX, moving: true);

        new ChangeVelocityCommand(adapters, item, events, new Vector2(0, 5)).Execute();
        Assert.Equal(new Vector2(0, 5), item.Properties["Velocity"]);
        Assert.Contains(events.Events, e => e.Type == "VelocityChanged");

        var (idleAdapters, idleItem, idleEvents) = Item();
        Assert.Throws<CommandRejectedException>(() =>
            new ChangeVelocityCommand(idleAdapters, idleItem, idleEvents, Vector2.UnitX).Execute());
    }

    [Fact]
    public void End_resets_velocity_and_is_idempotent()
    {
        var (adapters, item, events) = Item(velocity: Vector2.UnitX, moving: true);

        new EndMovementCommand(adapters, item, events).Execute();
        Assert.Equal(Vector2.Zero, item.Properties["Velocity"]);
        Assert.Equal(false, item.Properties["IsMoving"]);

        // Повторный End — no-op, без исключений.
        new EndMovementCommand(adapters, item, events).Execute();
    }

    /// <summary>
    /// Композиция по конспекту: Start → Change → End как макрокоманда,
    /// Position интегрируется скоростью между тиками.
    /// </summary>
    [Fact]
    public void Velocity_lifecycle_composes_into_macro()
    {
        var (adapters, item, events) = Item();

        var macro = new MacroCommand(
            new StartMovementCommand(adapters, item, events, new Vector2(1, 1)),
            new ChangeVelocityCommand(adapters, item, events, new Vector2(3, 0)),
            new EndMovementCommand(adapters, item, events));

        macro.Execute();

        Assert.Equal(false, item.Properties["IsMoving"]);
        Assert.Equal(Vector2.Zero, item.Properties["Velocity"]);
    }
}
