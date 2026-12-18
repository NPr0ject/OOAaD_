using GameEngine.Abstractions;
using GameEngine.Commands;

namespace GameEngine.Policies.SpaceArena;

/// <summary>
/// Policy-команды SpaceArena: игровая лексика живёт здесь, а не в ядре.
/// Каждая обёртка делегирует обобщённой <see cref="SpawnObjectCommand"/>,
/// сохраняя прежнее имя события и форму payload (NFR-02, демонстрация OCP).
/// </summary>
public sealed class SpawnShipCommand : ICommand
{
    private readonly SpawnObjectCommand _spawn;

    public SpawnShipCommand(IGameWorld world, Func<IGameItem> factory, IGameEventSink events)
    {
        _spawn = new SpawnObjectCommand(
            world,
            factory,
            events,
            "ShipSpawned",
            ship => $"Ship '{ship.Id}' appeared.");
    }

    public void Execute() => _spawn.Execute();
}

public sealed class SpawnMeteorCommand : ICommand
{
    private readonly SpawnObjectCommand _spawn;

    public SpawnMeteorCommand(IGameWorld world, Func<IGameItem> factory, IGameEventSink events)
    {
        _spawn = new SpawnObjectCommand(
            world,
            factory,
            events,
            "MeteorSpawned",
            meteor => $"Meteor '{meteor.Id}' appeared with its own velocity.");
    }

    public void Execute() => _spawn.Execute();
}

public sealed class CallFuelTruckCommand : ICommand
{
    private readonly SpawnObjectCommand _spawn;

    public CallFuelTruckCommand(IGameWorld world, Func<IGameItem> factory, IGameEventSink events)
    {
        _spawn = new SpawnObjectCommand(
            world,
            factory,
            events,
            "FuelTruckArrived",
            truck => $"Fuel truck '{truck.Id}' arrived.");
    }

    public void Execute() => _spawn.Execute();
}
