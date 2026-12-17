using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Policies.SpaceArena;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Переработка адаптера / Velocity»: свойство Velocity вычисляется
/// стратегией из Angle + Speed (корабль) и Direction * TrackSpeed (танк);
/// контракт IMovingObject не меняется, ключ — полное имя контракта.
/// </summary>
public sealed class VelocityStrategyTests
{
    [Fact]
    public void Ship_velocity_comes_from_angle_and_speed()
    {
        var item = new GameItem("ship-1", "starship", new Dictionary<string, object?>
        {
            ["Position"] = Vector2.Zero,
            ["Angle"] = new Angle(1, 4),
            ["Speed"] = 4d
        });

        var ship = AdapterFactoryBuilder.Create(typeof(Policies.SpaceArena.CheckAccessCommand).Assembly)
            .Create<IShip>(item);

        // Angle = 1/4 оборота = π/2: вектор (0, 4).
        Assert.Equal(0, ship.Velocity.X, 9);
        Assert.Equal(4, ship.Velocity.Y, 9);
    }

    [Fact]
    public void Tank_velocity_comes_from_direction_and_track_speed()
    {
        var item = new GameItem("tank-1", "tank", new Dictionary<string, object?>
        {
            ["Position"] = Vector2.Zero,
            ["TrackSpeed"] = 3d,
            ["Direction"] = new Vector2(2, 0)
        });

        var tank = AdapterFactoryBuilder.Create(typeof(Policies.SpaceArena.CheckAccessCommand).Assembly)
            .Create<ITank>(item);

        Assert.Equal(new Vector2(6, 0), tank.Velocity);
    }

    [Fact]
    public void Same_property_name_different_contracts_give_different_results()
    {
        // FR-07: два контракта с одинаковым свойством Velocity получают разные
        // стратегии и разные результаты.
        var shipItem = new GameItem("s", "starship", new Dictionary<string, object?>
        {
            ["Angle"] = new Angle(0, 1),
            ["Speed"] = 5d
        });
        var tankItem = new GameItem("t", "tank", new Dictionary<string, object?>
        {
            ["TrackSpeed"] = 2d,
            ["Direction"] = new Vector2(1, 1)
        });

        var factory = AdapterFactoryBuilder.Create(typeof(Policies.SpaceArena.CheckAccessCommand).Assembly);

        Assert.Equal(new Vector2(5, 0), factory.Create<IShip>(shipItem).Velocity);
        Assert.Equal(new Vector2(2, 2), factory.Create<ITank>(tankItem).Velocity);
    }

    [Fact]
    public void Angle_rotation_exact_through_adapter()
    {
        var item = new GameItem("rotor", "starship", new Dictionary<string, object?>
        {
            ["Angle"] = new Angle(1, 3),
            ["AngularVelocity"] = new Angle(1, 6)
        });

        var rotating = AdapterFactoryBuilder.Create(typeof(Policies.SpaceArena.CheckAccessCommand).Assembly)
            .Create<TestRotating>(item);

        var angle = rotating.Angle + rotating.AngularVelocity;

        // 1/3 + 1/6 = 1/2 — точно, без дрейфа double.
        Assert.Equal(new Angle(1, 2), angle);
    }
}

/// <summary>Ротация через производный контракт — проверка наследования стратегий.</summary>
public interface TestRotating : IRotatingObject
{
}
