using GameEngine.Abstractions;
using GameEngine.Commands;

namespace GameEngine.Policies.SpaceArena;

public static class MovementPolicies
{
    public static IReadOnlyDictionary<string, Func<ObjectTypeDefinition, CapabilityCommandFactory>> Bindings { get; } =
        new Dictionary<string, Func<ObjectTypeDefinition, CapabilityCommandFactory>>(StringComparer.Ordinal)
        {
            ["reverse.v1"] = type =>
            {
                Require<Vector2>(type, nameof(IReversible.Velocity));
                return (context, item, _) => new ReverseVelocityCommand(context.Adapters.Create<IReversible>(item));
            },
            ["heading.v1"] = type => Bind<IShip, Angle>(type, nameof(IShip.Angle), nameof(IShip.Speed)),
            ["tracks.v1"] = type => Bind<ITank, Vector2>(type, nameof(ITank.Direction), nameof(ITank.TrackSpeed))
        }.AsReadOnly();

    private static CapabilityCommandFactory Bind<TContract, TDirection>(
        ObjectTypeDefinition type, string direction, string speed)
        where TContract : class, IMovingObject
    {
        Require<Vector2>(type, nameof(IMovingObject.Position));
        Require<TDirection>(type, direction);
        Require<double>(type, speed);

        return (context, item, _) =>
            new MoveForwardCommand(context.Adapters.Create<TContract>(item), item.Id, context.Events);
    }

    private static void Require<T>(ObjectTypeDefinition type, string property)
    {
        var value = type.Properties.FirstOrDefault(p =>
            string.Equals(p.Name, property, StringComparison.OrdinalIgnoreCase))?.DefaultValue;
        if (value is not T)
        {
            throw new ArgumentException($"Property '{property}' needs a default of type {typeof(T).Name}.");
        }
    }
}
