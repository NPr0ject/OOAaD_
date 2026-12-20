using GameEngine.Abstractions;

namespace GameEngine.Commands;

public sealed class CheckFuelCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameItem _item;
    private readonly int _amount;

    public CheckFuelCommand(IAdapterFactory adapters, IGameItem item, int amount = 1)
    {
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _item = item ?? throw new ArgumentNullException(nameof(item));
        if (amount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Fuel amount must be positive.");
        }

        _amount = amount;
    }

    public void Execute()
    {
        var fueled = _adapters.Create<IFueledObject>(_item);
        if (fueled.Fuel < _amount)
        {
            throw new CommandRejectedException(
                $"Object '{_item.Id}' has {fueled.Fuel} fuel, but {_amount} is required.");
        }
    }
}

public sealed class MoveForwardCommand : ICommand
{
    private readonly Func<IMovingObject> _moving;
    private readonly string _id;
    private readonly IGameEventSink _events;

    public MoveForwardCommand(IAdapterFactory adapters, IGameItem item, IGameEventSink events)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        ArgumentNullException.ThrowIfNull(item);
        _moving = () => adapters.Create<IMovingObject>(item);
        _id = item.Id;
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public MoveForwardCommand(IMovingObject moving, string id, IGameEventSink events)
    {
        ArgumentNullException.ThrowIfNull(moving);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        _moving = () => moving;
        _id = id;
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public void Execute()
    {
        var moving = _moving();
        moving.Position = moving.Position + moving.Velocity;
        _events.Publish(new GameEvent(
            "ObjectMoved",
            $"Object '{_id}' moved to {moving.Position}.",
            new Dictionary<string, object?>
            {
                ["objectId"] = _id,
                ["position"] = moving.Position
            }));
    }
}

public sealed class SpendFuelCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;
    private readonly int _amount;

    public SpendFuelCommand(
        IAdapterFactory adapters,
        IGameItem item,
        IGameEventSink events,
        int amount = 1)
    {
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        if (amount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Fuel amount must be positive.");
        }

        _amount = amount;
    }

    public void Execute()
    {
        var fueled = _adapters.Create<IFueledObject>(_item);
        if (fueled.Fuel < _amount)
        {
            throw new CommandRejectedException(
                $"Object '{_item.Id}' has {fueled.Fuel} fuel, but {_amount} is required.");
        }

        fueled.Fuel -= _amount;
        _events.Publish(new GameEvent(
            "FuelSpent",
            $"Object '{_item.Id}' spent {_amount} fuel.",
            new Dictionary<string, object?>
            {
                ["objectId"] = _item.Id,
                ["fuel"] = fueled.Fuel
            }));
    }
}

public sealed class RefillFuelCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;

    public RefillFuelCommand(IAdapterFactory adapters, IGameItem item, IGameEventSink events)
    {
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public void Execute()
    {
        var fueled = _adapters.Create<IFueledObject>(_item);
        fueled.Fuel = fueled.MaxFuel;
        _events.Publish(new GameEvent(
            "FuelRefilled",
            $"Object '{_item.Id}' was refilled to {fueled.MaxFuel}.",
            new Dictionary<string, object?>
            {
                ["objectId"] = _item.Id,
                ["fuel"] = fueled.Fuel
            }));
    }
}

public sealed class CheckPositionCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameItem _item;
    private readonly Vector2 _min;
    private readonly Vector2 _max;

    public CheckPositionCommand(
        IAdapterFactory adapters,
        IGameItem item,
        Vector2 min,
        Vector2 max)
    {
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _min = min;
        _max = max;
    }

    public void Execute()
    {
        var position = _adapters.Create<IMovingObject>(_item).Position;
        if (position.X < _min.X || position.Y < _min.Y ||
            position.X > _max.X || position.Y > _max.Y)
        {
            throw new CommandRejectedException(
                $"Object '{_item.Id}' position {position} is outside [{_min}; {_max}].");
        }
    }
}

public sealed class RotateCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;

    public RotateCommand(IAdapterFactory adapters, IGameItem item, IGameEventSink events)
    {
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public void Execute()
    {
        var rotating = _adapters.Create<IRotatingObject>(_item);
        rotating.Angle = rotating.Angle + rotating.AngularVelocity;
        _events.Publish(new GameEvent(
            "ObjectRotated",
            $"Object '{_item.Id}' rotated to {rotating.Angle}.",
            new Dictionary<string, object?>
            {
                ["objectId"] = _item.Id,
                ["angle"] = rotating.Angle
            }));
    }
}

public sealed class CheckAngularVelocityCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameItem _item;

    public CheckAngularVelocityCommand(IAdapterFactory adapters, IGameItem item)
    {
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _item = item ?? throw new ArgumentNullException(nameof(item));
    }

    public void Execute()
    {
        var rotating = _adapters.Create<IRotatingObject>(_item);
        if (rotating.AngularVelocity.IsZero)
        {
            throw new CommandRejectedException(
                $"Object '{_item.Id}' cannot rotate because AngularVelocity is zero.");
        }
    }
}

/// <summary>Macro: check fuel → move forward → spend fuel.</summary>
public sealed class MoveCommand : ICommand
{
    private readonly ICommand _macro;

    public MoveCommand(
        IAdapterFactory adapters,
        IGameItem item,
        IGameEventSink events,
        int fuelCost = 1)
    {
        _macro = new MacroCommand(
            new CheckFuelCommand(adapters, item, fuelCost),
            new MoveForwardCommand(adapters, item, events),
            new SpendFuelCommand(adapters, item, events, fuelCost));
    }

    public void Execute() => _macro.Execute();
}

/// <summary>Macro: check angular velocity → rotate.</summary>
public sealed class TurnCommand : ICommand
{
    private readonly ICommand _macro;

    public TurnCommand(IAdapterFactory adapters, IGameItem item, IGameEventSink events)
    {
        _macro = new MacroCommand(
            new CheckAngularVelocityCommand(adapters, item),
            new RotateCommand(adapters, item, events));
    }

    public void Execute() => _macro.Execute();
}
