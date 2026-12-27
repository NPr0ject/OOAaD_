using GameEngine.Abstractions;
using GameEngine.Commands;

namespace GameEngine.Policies.SpaceArena;

/// <summary>
/// Команда выстрела фотонной торпедой (ТЗ №2, по образцу FireCommand из
/// референс-репозитория): создаётся объект-торпеда, он получает скорость
/// (Weapon.Setup-аналог), добавляется в мир (Game.Item.Add-аналог) и запускается
/// длительная операция движения (Actions.Start-аналог: capability Movement).
/// Боезапас списывается обобщённой macro-командой <see cref="ShootCommand"/>.
/// </summary>
public sealed class FireCommand : ICommand
{
    private readonly IAdapterFactory _adapters;
    private readonly IGameObjectStore _objects;
    private readonly IGameEventSink _events;
    private readonly IGameItem _shooter;
    private readonly Func<IGameItem> _torpedoFactory;
    private readonly Vector2 _direction;
    private readonly double _speed;
    private readonly Func<ICommand>? _movementFactory;

    public FireCommand(
        IAdapterFactory adapters,
        IGameObjectStore objects,
        IGameEventSink events,
        IGameItem shooter,
        Func<IGameItem> torpedoFactory,
        Vector2 direction,
        double speed = 1.0,
        Func<ICommand>? movementFactory = null)
    {
        _adapters = adapters ?? throw new ArgumentNullException(nameof(adapters));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _shooter = shooter ?? throw new ArgumentNullException(nameof(shooter));
        _torpedoFactory = torpedoFactory ?? throw new ArgumentNullException(nameof(torpedoFactory));
        _direction = direction;
        _speed = speed;
        _movementFactory = movementFactory;
    }

    public void Execute()
    {
        // 1. Обобщённый выстрел: боезапас + спавн объекта в мир.
        new ShootCommand(
            _adapters,
            _shooter,
            _objects,
            _torpedoFactory,
            _events,
            ammoCost: 1,
            eventType: "TorpedoLaunched",
            messageFactory: torpedo => $"Photon torpedo '{torpedo.Id}' launched.").Execute();

        // 2. Торпеда получает скорость по направлению (Weapon.Setup-аналог):
        //    спавн-фабрика уже положила Velocity — зададим точное значение.
        var spawned = _objects.Alive().LastOrDefault(item => item.Type == "torpedo");
        Require.That(spawned is not null,
            () => new InvalidOperationException("Torpedo object was not spawned."));
        var torpedo = spawned!;

        var normalized = _direction.Normalized();
        var moving = _adapters.Create<IMovingObject>(torpedo);
        moving.Position = _adapters.Create<IMovingObject>(_shooter).Position;
        var velocity = new Vector2(normalized.X * _speed, normalized.Y * _speed);
        ((IMutableGameItem)torpedo).SetProperty("Velocity", velocity);

        // 3. Запуск длительной операции движения (Actions.Start-аналог).
        var movement = _movementFactory?.Invoke() ?? new MoveForwardCommand(_adapters, torpedo, _events);
        movement.Execute();
    }
}
