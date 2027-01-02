using GameEngine.Abstractions;
using GameEngine.Commands;

namespace GameEngine.Policies.SpaceArena;

/// <summary>
/// Разрешает следующий выстрел с тика T + reloadTicks. Срок хранится
/// у стрелка и переносится вместе с остальными свойствами в snapshot.
/// </summary>
public sealed class ReloadingShootCommand : ICommand
{
    private const string ReadyAt = "NextShotTick";
    private readonly IMutableGameItem _shooter;
    private readonly IGameState _state;
    private readonly ICommand _shot;
    private readonly int _reloadTicks;

    public ReloadingShootCommand(
        IAdapterFactory adapters,
        IGameItem item,
        IGameWorld world,
        Func<IGameItem> projectileFactory,
        IGameEventSink events,
        int reloadTicks,
        int ammoCost = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(reloadTicks);
        ArgumentOutOfRangeException.ThrowIfNegative(ammoCost);
        _shooter = item as IMutableGameItem
            ?? throw new ArgumentException("Reload requires a mutable shooter.", nameof(item));
        _state = world ?? throw new ArgumentNullException(nameof(world));
        _reloadTicks = reloadTicks;
        _shot = ShotCommands[ammoCost == 0](
            adapters, item, world, projectileFactory, events, ammoCost);
    }

    private static readonly IReadOnlyDictionary<bool,
        Func<IAdapterFactory, IGameItem, IGameWorld, Func<IGameItem>, IGameEventSink, int, ICommand>> ShotCommands =
        new Dictionary<bool,
            Func<IAdapterFactory, IGameItem, IGameWorld, Func<IGameItem>, IGameEventSink, int, ICommand>>
        {
            [true] = (_, _, world, projectileFactory, events, _) =>
                new SpawnObjectCommand(world, projectileFactory, events, "ProjectileSpawned",
                    projectile => $"Projectile '{projectile.Id}' was spawned."),
            [false] = (adapters, item, world, projectileFactory, events, ammoCost) =>
                new ShootProjectileCommand(adapters, item, world, projectileFactory, events, ammoCost),
        };

    public void Execute()
    {
        var tick = _state.Tick;
        // JSON восстанавливает числовые свойства как double.
        Require.That(
            !_shooter.Properties.TryGetValue(ReadyAt, out var readyAt) ||
            tick >= Convert.ToInt32(readyAt),
            () => new CommandRejectedException(
                $"Object '{_shooter.Id}' is reloading until tick {readyAt}."));

        var next = checked(tick + _reloadTicks);
        _shot.Execute();
        _shooter.SetProperty(ReadyAt, next);
    }
}
