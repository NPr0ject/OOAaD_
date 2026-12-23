using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Policies.SpaceArena;
using Xunit;

namespace GameEngine.Tests;

public sealed class ReloadingShootTests
{
    private readonly GameWorld _world = new() { Tick = 5 };
    private readonly GameItem _shooter = new("a", "ship");
    private readonly InMemoryGameEventSink _events = new();
    private int _created;

    private ICommand Shot(int cost, int delay = 3) =>
        new ReloadingShootCommand(AdapterFactoryBuilder.Create(), _shooter, _world,
            () => new GameItem($"p{++_created}", "projectile"), _events, delay, cost);

    [Fact]
    public void Paid_shot_blocks_new_command_until_exact_ready_tick()
    {
        _shooter["Ammo"] = 4;
        Shot(2).Execute();
        Assert.Equal(8, _shooter["NextShotTick"]);
        var before = _events.Events.ToArray();

        _world.Tick = 7;
        var retry = Shot(2);
        Assert.Throws<CommandRejectedException>(retry.Execute);
        Assert.Equal(1, _created);
        Assert.Equal(2, _shooter["Ammo"]);
        Assert.Equal(before, _events.Events);
        Assert.Equal(8, _shooter["NextShotTick"]);

        _world.Tick = 8;
        retry.Execute();
        Assert.Equal(0, _shooter["Ammo"]);
        Assert.Equal(11, _shooter["NextShotTick"]);
        Assert.NotNull(_world.Find("p2"));
    }

    [Fact]
    public void Insufficient_ammo_does_not_start_reload()
    {
        _shooter["Ammo"] = 1;
        Assert.Throws<CommandRejectedException>(Shot(2).Execute);
        Assert.False(_shooter.HasProperty("NextShotTick"));
        Assert.Empty(_events.Events);
        Assert.Equal(0, _created);
    }

    [Fact]
    public void Free_shot_obeys_reload_without_ammo_property_or_cost()
    {
        var free = Shot(0);
        free.Execute();
        Assert.NotNull(_world.Find("p1"));
        Assert.Equal("ProjectileSpawned", Assert.Single(_events.Events).Type);
        Assert.False(_shooter.HasProperty("Ammo"));
        Assert.Throws<CommandRejectedException>(free.Execute);

        _shooter["Ammo"] = 5;
        _world.Tick = 8;
        free.Execute();
        Assert.Equal(5, _shooter["Ammo"]);
        Assert.False(_events.Contains("AmmoSpent"));
    }

    [Fact]
    public void Zero_delay_allows_two_shots_in_one_tick()
    {
        var shot = Shot(0, 0);
        shot.Execute();
        shot.Execute();
        Assert.Equal(2, _world.Objects.Count);
    }
}
