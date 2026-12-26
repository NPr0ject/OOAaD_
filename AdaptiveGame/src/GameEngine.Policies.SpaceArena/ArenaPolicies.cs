using GameEngine.Abstractions;

namespace GameEngine.Policies.SpaceArena;

public static class ArenaPolicies
{
    public static IReadOnlyDictionary<string, Func<ObjectTypeDefinition, CapabilityCommandFactory>> Bindings { get; } =
        new Dictionary<string, Func<ObjectTypeDefinition, CapabilityCommandFactory>>(MovementPolicies.Bindings, StringComparer.Ordinal)
        {
            ["shot.paid.v1"] = type => BindShot(type, 1),
            ["shot.free.v1"] = type => BindShot(type, 0)
        }.AsReadOnly();

    private static CapabilityCommandFactory BindShot(ObjectTypeDefinition type, int cost)
    {
        int Count(string name)
        {
            var value = type.Properties.SingleOrDefault(p => p.Name == name)?.DefaultValue;
            if (value is double number && number >= 0 && number <= int.MaxValue && number == Math.Truncate(number))
            {
                return (int)number;
            }
            throw new ArgumentException($"Property '{name}' must be a non-negative integer.");
        }

        var reload = Count("ReloadTicks");
        if (cost > 0)
        {
            Count("Ammo");
        }
        if (type.Properties.SingleOrDefault(p => p.Name == "Position")?.DefaultValue is not Vector2)
        {
            throw new ArgumentException("Property 'Position' requires a Vector2.");
        }

        return (context, item, _) =>
        {
            var world = context.ObjectStore as IGameWorld
                ?? throw new InvalidOperationException("Shooting requires a world with a simulation clock.");
            IGameItem CreateProjectile()
            {
                var prefix = FormattableString.Invariant($"shot-{world.Tick}-{item.Id}");
                var id = prefix;
                var suffix = 0;
                while (world.Find(id) is not null || world.IsDestroyed(id))
                {
                    id = FormattableString.Invariant($"{prefix}-{++suffix}");
                }
                return new GameItem(id, "Projectile", new Dictionary<string, object?>
                {
                    ["Position"] = item.Properties["Position"], ["Source"] = item.Id
                });
            }
            return new ReloadingShootCommand(context.Adapters, item, world, CreateProjectile,
                context.Events, reload, cost);
        };
    }
}
