using System.Globalization;
using GameEngine.Abstractions;

namespace GameEngine.Policies.SpaceArena;

/// <summary>
/// Правило инерции: после каждого шага объекты со свойствами Position и
/// Velocity сдвигаются на свою скорость, а объекты со свойством Fuel тратят
/// по единице топлива за тик; топливо на нуле уничтожает объект (кончился
/// запас хода — объект сгорает). Движок исполняет один тик одной командой,
/// поэтому и шаг интеграции, и расход топлива совпадают с тиком (стр. 26–32
/// конспекта: движение — интеграция скорости, а не «телепорт»).
/// </summary>
public sealed class InertiaRule : IGameRule
{
    public static readonly InertiaRule Instance = new();

    private InertiaRule()
    {
    }

    public string Name => "arena.inertia.v1";

    public void Apply(GameRuleContext context)
    {
        foreach (var item in context.Objects.Alive())
        {
            Burn(context, item);
            Drift(context, item);
        }
    }

    /// <summary>
    /// Расход топлива. У снарядов фитиль тикает каждый тик — выстрел живёт
    /// отведённый ему срок даже без движения; у остальных объектов топливо
    /// тратит только ход (объект без Velocity не расходует запас).
    /// </summary>
    private static void Burn(GameRuleContext context, IGameItem item)
    {
        var burning = (item.Type == ProjectileImpactRule.ProjectileType
                || (item.Properties.GetValueOrDefault("Velocity") as Vector2? ?? Vector2.Zero) != Vector2.Zero)
            && item.Properties.GetValueOrDefault("Fuel") is double or int or long;
        _ = !burning || Flow.Once(() => BurnStep(context, item));
    }

    private static void BurnStep(GameRuleContext context, IGameItem item)
    {
        var mutable = Mutable(item);
        var fuel = Convert.ToDouble(mutable.GetProperty("Fuel"), CultureInfo.InvariantCulture) - 1;
        mutable.SetProperty("Fuel", fuel);
        _ = fuel > 0 || Flow.Once(() => Destroy(context, item, "ran out of fuel"));
    }

    private static void Drift(GameRuleContext context, IGameItem item)
    {
        var velocity = item.Properties.GetValueOrDefault("Velocity") as Vector2? ?? Vector2.Zero;
        var drifting = velocity != Vector2.Zero
            && item.Properties.GetValueOrDefault("Position") is Vector2;
        // Нет скорости или позиции — объект статичен; уничтоженный не двигается.
        _ = !drifting
            || context.Destroyed.IsDestroyed(item.Id)
            || Flow.Once(() => Step(context, item, velocity));
    }

    private static void Step(GameRuleContext context, IGameItem item, Vector2 velocity)
    {
        var mutable = Mutable(item);
        var position = Position(mutable);
        var next = position + velocity;
        mutable.SetProperty("Position", next);
        context.Events.Publish(new GameEvent(
            "ObjectMoved",
            $"Object '{item.Id}' drifted to {next}.",
            new Dictionary<string, object?>
            {
                ["objectId"] = item.Id,
                ["position"] = next
            }));
    }

    internal static void Destroy(GameRuleContext context, IGameItem item, string cause)
    {
        context.Destroyed.MarkDestroyed(item.Id);
        context.Events.Publish(new GameEvent(
            "ObjectDestroyed",
            $"Object '{item.Id}' was destroyed: {cause}.",
            new Dictionary<string, object?> { ["objectId"] = item.Id }));
    }

    /// <summary>Запись свойств через узкий порт: правило не зависит от класса GameItem.</summary>
    internal static IMutableGameItem Mutable(IGameItem item) =>
        item as IMutableGameItem
        ?? throw new InvalidOperationException($"Object '{item.Id}' does not support property writes.");

    /// <summary>Позиция объекта: свойство обязано быть вектором.</summary>
    internal static Vector2 Position(IMutableGameItem item)
    {
        var value = item.GetProperty("Position");
        Require.That(value is Vector2, () => new InvalidOperationException(
            $"Object '{item.Id}' has no Vector2 'Position'."));
        return (Vector2)value!;
    }
}

/// <summary>
/// Правило попадания: снаряд (объект типа <see cref="ProjectileType"/>),
/// оказавшийся вплотную к чужому объекту, взрывается. Цель получает урон,
/// если у неё есть свойство HP, и уничтожается при обнулении здоровья.
/// </summary>
public sealed class ProjectileImpactRule : IGameRule
{
    public const string ProjectileType = "Projectile";
    public const string SourceProperty = "Source";
    public const string HealthProperty = "HP";

    /// <summary>Радиус контакта: снаряд засчитывается вплотную к цели.</summary>
    private const double HitRadius = 1.0;

    public static readonly ProjectileImpactRule Instance = new();

    private ProjectileImpactRule()
    {
    }

    public string Name => "arena.projectile-impact.v1";

    public void Apply(GameRuleContext context)
    {
        foreach (var projectile in context.Objects.FindByType(ProjectileType))
        {
            // Уничтоженный снаряд попаданий не ищет.
            _ = context.Destroyed.IsDestroyed(projectile.Id)
                || Flow.Once(() => Check(context, projectile));
        }
    }

    private static void Check(GameRuleContext context, IGameItem projectile)
    {
        var source = projectile.Properties.GetValueOrDefault(SourceProperty);
        var target = context.Objects.Alive()
            .Where(item => !OwnSide(item, projectile.Id, source))
            .Where(item => !item.Properties.ContainsKey(SourceProperty))
            .OrderBy(item => item.Id, StringComparer.Ordinal)
            .FirstOrDefault(item => CloseTo(item, projectile));

        _ = target is null || Flow.Once(() => Hit(context, projectile, target));
    }

    /// <summary>Снаряд не бьёт себя и выстрелы своего же стрелка.</summary>
    private static bool OwnSide(IGameItem item, string projectileId, object? source) =>
        Equals(item.Id, projectileId)
        || Equals(item.Id, source)
        || Equals(item.Properties.GetValueOrDefault(SourceProperty), source);

    /// <summary>Контакт: расстояние между позициями не превышает радиуса попадания.</summary>
    private static bool CloseTo(IGameItem item, IGameItem projectile) =>
        item.Properties.GetValueOrDefault("Position") is Vector2 spot
        && projectile.Properties.GetValueOrDefault("Position") is Vector2 origin
        && (spot - origin).Length <= HitRadius;

    private static void Hit(GameRuleContext context, IGameItem projectile, IGameItem target)
    {
        context.Events.Publish(new GameEvent(
            "CollisionDetected",
            $"Projectile '{projectile.Id}' hit object '{target.Id}'.",
            new Dictionary<string, object?>
            {
                ["firstId"] = projectile.Id,
                ["secondId"] = target.Id
            }));
        InertiaRule.Destroy(context, projectile, "hit the target");
        Damage(context, target);
    }

    private static void Damage(GameRuleContext context, IGameItem target)
    {
        var vulnerable = target.Properties.GetValueOrDefault(HealthProperty) is double or int or long;
        _ = !vulnerable || Flow.Once(() => ApplyDamage(context, target));
    }

    private static void ApplyDamage(GameRuleContext context, IGameItem target)
    {
        var mutable = InertiaRule.Mutable(target);
        var health = Convert.ToDouble(
            mutable.GetProperty(HealthProperty),
            CultureInfo.InvariantCulture);
        var next = health - 1;
        mutable.SetProperty(HealthProperty, next);
        context.Events.Publish(new GameEvent(
            "DamageTaken",
            $"Object '{target.Id}' took 1 damage: HP = {next}.",
            new Dictionary<string, object?>
            {
                ["objectId"] = target.Id,
                ["hp"] = next
            }));
        _ = next > 0 || Flow.Once(() => InertiaRule.Destroy(context, target, "health depleted"));
    }
}