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
            Require.That(
                value is double number && number >= 0 && number <= int.MaxValue && number == Math.Truncate(number),
                () => new ArgumentException($"Property '{name}' must be a non-negative integer."));
            return (int)(double)value!;
        }

        var reload = Count("ReloadTicks");
        _ = cost > 0 && Flow.Once(() => Count("Ammo"));

        Require.That(type.Properties.SingleOrDefault(p => p.Name == "Position")?.DefaultValue is Vector2,
            () => new ArgumentException("Property 'Position' requires a Vector2."));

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
                    ["Position"] = item.Properties["Position"],
                    ["Velocity"] = MuzzleVelocity(item),
                    ["Fuel"] = ProjectileFuse,
                    ["Source"] = item.Id
                });
            }
            return new ReloadingShootCommand(context.Adapters, item, world, CreateProjectile,
                context.Events, reload, cost);
        };
    }

    /// <summary>Снаряд покидает носитель быстрее носителя: удвоенная скорость.</summary>
    private static object MuzzleVelocity(IGameItem shooter)
    {
        var velocity = shooter.Properties.GetValueOrDefault("Velocity") as Vector2? ?? Vector2.Zero;
        return MuzzleBoost[velocity != Vector2.Zero](velocity);
    }

    /// <summary>Фитиль снаряда: столько тиков снаряд живёт, потом сгорает.</summary>
    private const double ProjectileFuse = 8;

    /// <summary>Скорость снаряда: у носителя со скоростью — удвоенная, иначе нулевая.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<Vector2, object>> MuzzleBoost =
        new Dictionary<bool, Func<Vector2, object>>
        {
            [true] = velocity => velocity * 2,
            [false] = _ => Vector2.Zero,
        };
}
