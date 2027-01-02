using System.Globalization;
using GameEngine.Abstractions;
using GameEngine.Adapters;

[assembly: PropertyStrategyAttribute(
    typeof(GameEngine.Policies.SpaceArena.IShip),
    "Velocity",
    typeof(GameEngine.Policies.SpaceArena.ShipVelocityStrategy))]
[assembly: PropertyStrategyAttribute(
    typeof(GameEngine.Policies.SpaceArena.ITank),
    "Velocity",
    typeof(GameEngine.Policies.SpaceArena.TankVelocityStrategy))]

namespace GameEngine.Policies.SpaceArena;

/// <summary>
/// Корабль как контракт: направление задаётся точным углом k/n, скорость — числом.
/// </summary>
public interface IShip : IMovingObject
{
    Angle Angle { get; }

    double Speed { get; }
}

/// <summary>Танк как контракт: скорость гусениц и направление движения.</summary>
public interface ITank : IMovingObject
{
    double TrackSpeed { get; }

    Vector2 Direction { get; }
}

/// <summary>
/// Стратегия чтения <c>Velocity</c> для <see cref="IShip"/>: вектор скорости
/// вычисляется из <c>Angle</c> и <c>Speed</c> — по лекции
/// <c>(cos(angle) * v, sin(angle) * v)</c>. Контракт <see cref="IMovingObject"/>
/// не меняется: стратегия подключается assembly-атрибутом policy-библиотеки
/// (FR-06), интерфейсы не знают о вычислении.
/// </summary>
public sealed class ShipVelocityStrategy : ReadOnlyPropertyStrategy
{
    public override object? Read(IGameItem item, PropertyKey key)
    {
        var auto = new AutoPropertyStrategy();
        var heading = AsAngle(item, auto.Read(item, PropertyKey.For(item.GetType(), "Angle")));
        var speed = Convert.ToDouble(
            auto.Read(item, PropertyKey.For(item.GetType(), "Speed")),
            CultureInfo.InvariantCulture);

        var radians = heading.ToRadians();
        return new Vector2(Math.Cos(radians) * speed, Math.Sin(radians) * speed);
    }

    private static Angle AsAngle(IGameItem item, object? value)
    {
        Require.That(value is Angle, () => new InvalidOperationException(
            $"Property 'Angle' of '{item.Id}' must be an Angle, got '{value?.GetType().FullName ?? "null"}'."));
        return (Angle)value!;
    }
}

/// <summary>
/// Стратегия чтения <c>Velocity</c> для <see cref="ITank"/>: вектор скорости —
/// <c>Direction * TrackSpeed</c>. Тот же контракт <c>Velocity</c>, другая
/// формула: ключи полных имён контрактов дают разные стратегии (FR-07).
/// </summary>
public sealed class TankVelocityStrategy : ReadOnlyPropertyStrategy
{
    public override object? Read(IGameItem item, PropertyKey key)
    {
        var auto = new AutoPropertyStrategy();
        var trackSpeed = Convert.ToDouble(
            auto.Read(item, PropertyKey.For(item.GetType(), "TrackSpeed")),
            CultureInfo.InvariantCulture);
        var rawDirection = auto.Read(item, PropertyKey.For(item.GetType(), "Direction"));
        Require.That(rawDirection is Vector2, () => new InvalidOperationException(
            $"Property 'Direction' of '{item.Id}' must be a Vector2."));
        var direction = (Vector2)rawDirection!;

        return direction * trackSpeed;
    }
}
