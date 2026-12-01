using GameEngine.Abstractions;

namespace GameEngine.Commands;

public sealed class CheckAmmoCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameItem _item;
    private readonly int _amount;

    public CheckAmmoCommand(IAdapterFactory adapters, IGameItem item, int amount = 1)
    {
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _item = item ?? throw new ArgumentNullException(nameof(item));
        if (amount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Ammo amount must be positive.");
        }

        _amount = amount;
    }

    public void Execute()
    {
        var armed = _adapters.Create<IArmedObject>(_item);
        if (armed.Ammo < _amount)
        {
            throw new CommandRejectedException(
                $"Object '{_item.Id}' has {armed.Ammo} ammo, but {_amount} is required.");
        }
    }
}

public sealed class SpendAmmoCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;
    private readonly int _amount;

    public SpendAmmoCommand(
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
            throw new ArgumentOutOfRangeException(nameof(amount), "Ammo amount must be positive.");
        }

        _amount = amount;
    }

    public void Execute()
    {
        var armed = _adapters.Create<IArmedObject>(_item);
        if (armed.Ammo < _amount)
        {
            throw new CommandRejectedException(
                $"Object '{_item.Id}' has {armed.Ammo} ammo, but {_amount} is required.");
        }

        armed.Ammo -= _amount;
        _events.Publish(new GameEvent(
            "AmmoSpent",
            $"Object '{_item.Id}' spent {_amount} ammo.",
            new Dictionary<string, object?>
            {
                ["objectId"] = _item.Id,
                ["ammo"] = armed.Ammo
            }));
    }
}

/// <summary>
/// Обобщённая macro-команда выстрела: проверка боеприпаса → появление нового
/// объекта → расход боеприпаса. Игровая лексика остаётся в policy-библиотеке:
/// имя события и текст сообщения передаются параметрами (как в
/// <see cref="SpawnObjectCommand"/>), а по умолчанию используются обобщённые
/// значения. Ядро не знает, что именно появляется, — снаряд, метеор или
/// что-то ещё; игровой вариант живёт в GameEngine.Policies.SpaceArena.
/// </summary>
public sealed class ShootCommand : ICommand
{
    /// <summary>Обобщённое имя события по умолчанию.</summary>
    public const string DefaultEventType = "ObjectSpawned";

    private readonly ICommand _macro;

    public ShootCommand(
        IAdapterFactory adapters,
        IGameItem item,
        IGameObjectStore objects,
        Func<IGameItem> spawnedFactory,
        IGameEventSink events,
        int ammoCost = 1,
        string eventType = DefaultEventType,
        Func<IGameItem, string>? messageFactory = null)
    {
        _macro = new MacroCommand(
            new CheckAmmoCommand(adapters, item, ammoCost),
            new SpawnObjectCommand(
                objects,
                spawnedFactory,
                events,
                eventType,
                messageFactory ?? (spawned => $"Object '{spawned.Id}' was spawned.")),
            new SpendAmmoCommand(adapters, item, events, ammoCost));
    }

    public void Execute() => _macro.Execute();
}
