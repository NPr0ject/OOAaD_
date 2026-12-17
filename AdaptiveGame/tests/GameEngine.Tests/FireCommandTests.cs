using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Policies.SpaceArena;
using GameEngine.Policies.Collisions;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// ТЗ №2 по образцу референс-репозитория: FireCommand создаёт торпеду, задаёт
/// ей скорость по направлению, добавляет в мир и запускает движение; попадание
/// выводит корабль из строя.
/// </summary>
public sealed class FireCommandTests
{
    private static (GameWorld World, IAdapterFactory Adapters, InMemoryGameEventSink Events, GameItem Shooter) Scene()
    {
        var world = new GameWorld();
        var shooter = new GameItem("ship-1", "ship", new Dictionary<string, object?>
        {
            ["Position"] = new Vector2(10, 10),
            ["Velocity"] = Vector2.Zero,
            ["Ammo"] = 3,
            ["MaxAmmo"] = 3
        });
        world.Add(shooter);
        return (world, AdapterFactoryBuilder.Create(), new InMemoryGameEventSink(), shooter);
    }

    private static GameItem TorpedoFactory()
    {
        var index = Interlocked.Increment(ref _torpedoCounter);
        return new GameItem($"torpedo-{index}", "torpedo", new Dictionary<string, object?>
        {
            ["Position"] = Vector2.Zero,
            ["Velocity"] = Vector2.Zero,
            ["IsMoving"] = false
        });
    }

    private static int _torpedoCounter;

    private static Policies.Collisions.GeometryPoint ToPoint(Vector2 vector) =>
        new(vector.X, vector.Y);

    [Fact]
    public void Fire_spends_ammo_spawns_torpedo_and_moves_it()
    {
        var (world, adapters, events, shooter) = Scene();

        new FireCommand(
            adapters,
            world,
            events,
            shooter,
            TorpedoFactory,
            direction: new Vector2(0, 1),
            speed: 5).Execute();

        // Боезапас списан.
        Assert.Equal(2, shooter.Properties["Ammo"]);
        // Торпеда в мире.
        var torpedo = Assert.Single(world.Objects, item => item.Type == "torpedo");
        // Позиция после первого шага движения: старт + скорость.
        Assert.Equal(new Vector2(10, 15), torpedo.Properties["Position"]);
        Assert.Equal(new Vector2(0, 5), torpedo.Properties["Velocity"]);
        // События выстрела и движения.
        Assert.Contains(events.Events, e => e.Type == "TorpedoLaunched");
        Assert.Contains(events.Events, e => e.Type == "ObjectMoved");
    }

    [Fact]
    public void Fire_without_ammo_is_rejected_and_torpedo_not_spawned()
    {
        var (world, adapters, events, shooter) = Scene();
        ((GameItem)shooter).SetProperty("Ammo", 0);

        Assert.Throws<CommandRejectedException>(() =>
            new FireCommand(
                adapters,
                world,
                events,
                shooter,
                TorpedoFactory,
                new Vector2(1, 0),
                5).Execute());

        Assert.DoesNotContain(world.Objects, item => item.Type == "torpedo");
    }

    [Fact]
    public void Torpedo_hit_disables_ship_and_win_condition_fires()
    {
        var (world, adapters, events, shooter) = Scene();
        var target = new GameItem("ship-2", "ship", new Dictionary<string, object?>
        {
            ["Position"] = new Vector2(11, 10),
            ["Velocity"] = Vector2.Zero,
            ["Team"] = "blue"
        });
        world.Add(target);
        ((GameItem)shooter).SetProperty("Team", "red");
        world.Status = GameStatus.Running;

        // Торпеда долетела до цели: проверка коллизии по вектору сближения.
        new CheckCollisionCommand(
            destroyed: world,
            events,
            first: shooter,
            second: target,
            positionOf: item => ToPoint((Vector2)item.Properties["Position"]!),
            // Вектор сближения: (10,10) - (11,10) = (-1, 0).
            vectors: new[] { new[] { -1, 0, 0, 0 } },
            onCollision: (first, second) =>
                new DestroyShipCommand(world, second, events).Execute()).Execute();

        Assert.True(world.IsDestroyed("ship-2"));

        // Победа: осталась одна команда.
        new CheckWinConditionCommand(world, world, events).Execute();

        Assert.Equal(GameStatus.Finished, world.Status);
        Assert.Equal("red", world.WinnerTeam);
        Assert.Contains(events.Events, e => e.Type == "GameFinished");
    }
}
