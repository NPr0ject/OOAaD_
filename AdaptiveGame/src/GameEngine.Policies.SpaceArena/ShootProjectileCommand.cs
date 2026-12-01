using GameEngine.Abstractions;
using GameEngine.Commands;

namespace GameEngine.Policies.SpaceArena;

/// <summary>
/// Policy-команда SpaceArena «выстрел»: macro-композиция ядра
/// (<see cref="ShootCommand"/>) с игровой лексикой — событием
/// <c>ProjectileSpawned</c> и текстом про снаряд. Ядро этих слов не содержит:
/// имя события и сообщение приходят в обобщённую команду параметрами
/// (NFR-01/NFR-02, находка №7 из docs/reviewer-report.md §4.7).
/// </summary>
public sealed class ShootProjectileCommand : ICommand
{
    private readonly ShootCommand _shoot;

    public ShootProjectileCommand(
        IAdapterFactory adapters,
        IGameItem item,
        IGameObjectStore objects,
        Func<IGameItem> projectileFactory,
        IGameEventSink events,
        int ammoCost = 1)
    {
        _shoot = new ShootCommand(
            adapters,
            item,
            objects,
            projectileFactory,
            events,
            ammoCost,
            "ProjectileSpawned",
            projectile => $"Projectile '{projectile.Id}' was spawned.");
    }

    public void Execute() => _shoot.Execute();
}
