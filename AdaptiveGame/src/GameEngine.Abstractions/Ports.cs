namespace GameEngine.Abstractions;

/// <summary>
/// Узкий порт разрешения команд. Команды не должны зависеть от статического IoC:
/// адаптер над scope передаётся из composition root.
/// </summary>
public interface ICommandResolver
{
    ICommand Resolve(string key, params object[] args);
}

/// <summary>Общие узкие порты, которые используют команды.</summary>
public interface IMovingObject
{
    Vector2 Position { get; set; }

    Vector2 Velocity { get; }
}

public interface IRotatingObject
{
    double Angle { get; set; }

    double AngularVelocity { get; }
}

public interface IFueledObject
{
    int Fuel { get; set; }

    int MaxFuel { get; }
}

public interface IArmedObject
{
    int Ammo { get; set; }

    int MaxAmmo { get; }
}

public interface IDestructibleObject
{
    int Health { get; set; }

    bool IsDestroyed { get; }
}

public interface ITeamObject
{
    string Team { get; }
}
