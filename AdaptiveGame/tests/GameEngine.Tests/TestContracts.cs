using GameEngine.Abstractions;

namespace GameEngine.Tests;

public interface ITestMoving
{
    Vector2 Position { get; set; }

    Vector2 Velocity { get; }
}

public interface ITestRotating
{
    Angle Angle { get; set; }

    Angle AngularVelocity { get; }
}

public interface ITestFueled
{
    int Fuel { get; set; }

    int MaxFuel { get; }
}

public interface ITestArmed
{
    int Ammo { get; set; }

    int MaxAmmo { get; }
}

public interface ITestDestructible
{
    int Health { get; set; }

    bool IsDestroyed { get; }
}

public interface ITestTeam
{
    string Team { get; }
}

public interface ITestBasePosition
{
    Vector2 Position { get; set; }
}

public interface ITestDerivedPosition : ITestBasePosition
{
}

public interface ITestSpecificPosition : ITestBasePosition
{
}

public interface ITestCommandMoving
{
    Vector2 Position { get; set; }

    void Move(Vector2 delta);
}

public interface ITestClrPosition
{
    Vector2 Position { get; set; }
}

public sealed class DerivedTestItem : GameItem
{
    public DerivedTestItem(string id, string type)
        : base(id, type)
    {
    }

    public Vector2 Position { get; set; }
}

public interface ITestShipVelocity
{
    Vector2 Velocity { get; }
}

public interface ITestTankVelocity
{
    Vector2 Velocity { get; }
}

/// <summary>Контракт для стратегии, которая умеет только читать (ISP).</summary>
public interface ITestReadOnlyPosition
{
    Vector2 Position { get; set; }
}

/// <summary>Базовый контракт с методом — для проверки кэша MethodInfo.</summary>
public interface ITestBaseMovement
{
    Vector2 Position { get; set; }

    void Move(Vector2 delta);
}

public interface ITestDerivedMovement : ITestBaseMovement
{
}

/// <summary>Контракт, метод которого совпадает с публичным CLR-методом объекта.</summary>
public interface ITestClrAdvance
{
    int AdvanceCount { get; }

    void Advance(Vector2 delta);
}

public sealed class AdvancingItem : GameItem
{
    public AdvancingItem(string id, string type)
        : base(id, type)
    {
    }

    public int AdvanceCount { get; private set; }

    public void Advance(Vector2 delta) => AdvanceCount++;
}

/// <summary>
/// Read-only стратегия, реализующая ТОЛЬКО <see cref="IReadPropertyStrategy"/>:
/// у неё нет метода <c>Write</c>, поэтому реестр регистрирует её лишь на чтение.
/// </summary>
public sealed class ReadOnlyReadStrategy : IReadPropertyStrategy
{
    public bool CanWrite => false;

    public object? Read(IGameItem item, PropertyKey key) => new Vector2(21, 22);
}

public sealed class BasePositionStrategy : ReadOnlyPropertyStrategy
{
    public override object? Read(IGameItem item, PropertyKey key) => new Vector2(7, 9);
}

public sealed class SpecificPositionStrategy : ReadOnlyPropertyStrategy
{
    public override object? Read(IGameItem item, PropertyKey key) => new Vector2(11, 12);
}

public sealed class ShipVelocityStrategy : ReadOnlyPropertyStrategy
{
    public override object? Read(IGameItem item, PropertyKey key) => new Vector2(1, 2);
}

public sealed class TankVelocityStrategy : ReadOnlyPropertyStrategy
{
    public override object? Read(IGameItem item, PropertyKey key) => new Vector2(3, 4);
}

/// <summary>
/// Двойник <see cref="IAdapterFactory"/> для DIP-теста composition root:
/// делегирует реальной фабрике и считает вызовы.
/// </summary>
public sealed class RecordingAdapterFactory : IAdapterFactory
{
    private readonly IAdapterFactory _inner;

    public RecordingAdapterFactory(IAdapterFactory inner) =>
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public int Created { get; private set; }
    public Type? LastContract { get; private set; }

    public T Create<T>(IGameItem item) where T : class
    {
        Created++;
        LastContract = typeof(T);
        return _inner.Create<T>(item);
    }
}

/// <summary>Двойник <see cref="IGameEventSink"/> для DIP-теста composition root.</summary>
public sealed class RecordingEventSink : IGameEventSink
{
    private readonly List<GameEvent> _events = new();

    public IReadOnlyList<GameEvent> Events => _events;

    public void Publish(GameEvent gameEvent)
    {
        ArgumentNullException.ThrowIfNull(gameEvent);
        _events.Add(gameEvent);
    }
}
