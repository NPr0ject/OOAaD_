using GameEngine.Abstractions;

namespace GameEngine.Commands;

/// <summary>
/// Контракт объекта, который может двигаться со стартом/остановкой движения:
/// движение не «телепорт», а интеграция скорости по тикам (стр. 26–32: вопрос
/// «Изменение velocity?» — семейство Start/Change/End для управления движением).
/// </summary>
public interface IVelocityControlledObject
{
    Vector2 Velocity { get; set; }

    bool IsMoving { get; set; }
}

/// <summary>Начать движение: скорость становится ненулевой, объект помечается движущимся.</summary>
public sealed class StartMovementCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;
    private readonly Vector2 _velocity;

    public StartMovementCommand(
        IAdapterFactory adapters,
        IGameItem item,
        IGameEventSink events,
        Vector2 velocity)
    {
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _velocity = velocity;
    }

    public void Execute()
    {
        var moving = _adapters.Create<IVelocityControlledObject>(_item);
        MovementPrecondition.Require(moving, expected: false, () => $"Object '{_item.Id}' is already moving; stop it before starting again.");

        moving.Velocity = _velocity;
        moving.IsMoving = true;
        _events.Publish(new GameEvent(
            "MovementStarted",
            $"Object '{_item.Id}' started moving with velocity {_velocity}.",
            new Dictionary<string, object?>
            {
                ["objectId"] = _item.Id,
                ["velocity"] = _velocity
            }));
    }
}

/// <summary>Изменить скорость движущегося объекта (конспект: «Изменение velocity?»).</summary>
public sealed class ChangeVelocityCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;
    private readonly Vector2 _velocity;

    public ChangeVelocityCommand(
        IAdapterFactory adapters,
        IGameItem item,
        IGameEventSink events,
        Vector2 velocity)
    {
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _velocity = velocity;
    }

    public void Execute()
    {
        var moving = _adapters.Create<IVelocityControlledObject>(_item);
        MovementPrecondition.Require(moving, expected: true, () => $"Object '{_item.Id}' is not moving; start movement before changing velocity.");

        moving.Velocity = _velocity;
        _events.Publish(new GameEvent(
            "VelocityChanged",
            $"Object '{_item.Id}' changed velocity to {_velocity}.",
            new Dictionary<string, object?>
            {
                ["objectId"] = _item.Id,
                ["velocity"] = _velocity
            }));
    }
}

/// <summary>Закончить движение: скорость обнуляется, объект перестаёт двигаться.</summary>
public sealed class EndMovementCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;

    public EndMovementCommand(IAdapterFactory adapters, IGameItem item, IGameEventSink events)
    {
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public void Execute()
    {
        var moving = _adapters.Create<IVelocityControlledObject>(_item);

        // Остановка не движущегося объекта — no-op: состояние не трогаем.
        _ = !moving.IsMoving || Flow.Once(() => Stop(moving));
    }

    private void Stop(IVelocityControlledObject moving)
    {
        moving.Velocity = Vector2.Zero;
        moving.IsMoving = false;
        _events.Publish(new GameEvent(
            "MovementEnded",
            $"Object '{_item.Id}' stopped moving.",
            new Dictionary<string, object?> { ["objectId"] = _item.Id }));
    }
}

internal static class MovementPrecondition
{
    internal static void Require(IVelocityControlledObject moving, bool expected, Func<string> error) =>
        Abstractions.Require.That(moving.IsMoving == expected,
            () => new CommandRejectedException(error()));
}
