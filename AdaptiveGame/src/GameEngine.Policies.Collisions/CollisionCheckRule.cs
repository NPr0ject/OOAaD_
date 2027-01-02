using System.Globalization;
using GameEngine.Abstractions;

namespace GameEngine.Policies.Collisions;

/// <summary>
/// Правило столкновений для мира: для живых объектов с Position проверяет
/// контакт по ограничивающим квадратам и свип-пересечение по относительной
/// скорости через <see cref="CollisionChecker"/>. Публикует CollisionDetected
/// для каждой пары один раз за проход; объекты-снаряды с Source не трогает,
/// чтобы не дублировать правило попадания.
/// </summary>
public sealed class CollisionCheckRule : IGameRule
{
    public static readonly CollisionCheckRule Instance = new();

    private CollisionCheckRule()
    {
    }

    public string Name => "collision.sweep.v1";

    public void Apply(GameRuleContext context)
    {
        var located = context.Objects.Alive()
            .Where(item => item.Properties.GetValueOrDefault("Position") is Vector2)
            .Where(item => !item.Properties.ContainsKey("Source"))
            .Select(item => new LocatedItem(item, (Vector2)item.Properties.GetValueOrDefault("Position")!))
            .ToArray();

        var pairs = from first in located
                    from second in located
                    where string.CompareOrdinal(first.Item.Id, second.Item.Id) < 0
                    select (First: first, Second: second);

        foreach (var pair in pairs)
        {
            var delta = pair.Second.Position - pair.First.Position;
            var relative = Velocity(pair.First.Item) - Velocity(pair.Second.Item);
            var sizes = Size(pair.First.Item) + Size(pair.Second.Item);
            var contact = delta.Length <= sizes;
            var reach = relative.Length + Size(pair.First.Item);
            var swept = relative != Vector2.Zero && CollisionChecker.FindIntersections(
                Square(pair.First.Position, Size(pair.First.Item)),
                Square(pair.Second.Position, Size(pair.Second.Item)),
                new GeometryPoint(relative.X, relative.Y))
                .Any(point => Distance(point, pair.First.Position) <= reach);
            _ = !(contact || swept) || Flow.Once(() => Report(context, pair.First, pair.Second));
        }
    }

    private static void Report(GameRuleContext context, LocatedItem first, LocatedItem second)
    {
        context.Events.Publish(new GameEvent(
            "CollisionDetected",
            $"Objects '{first.Item.Id}' and '{second.Item.Id}' collided.",
            new Dictionary<string, object?>
            {
                ["firstId"] = first.Item.Id,
                ["secondId"] = second.Item.Id,
                ["firstPosition"] = first.Position,
                ["secondPosition"] = second.Position
            }));
        Damage(context, first.Item);
        Damage(context, second.Item);
    }

    /// <summary>Контакт снимает единицу HP у объекта, если здоровье задано.</summary>
    private static void Damage(GameRuleContext context, IGameItem item)
    {
        var target = item as IMutableGameItem;
        var vulnerable = target is not null && item.Properties.GetValueOrDefault("HP") is double or int or long;
        _ = !vulnerable || Flow.Once(() =>
        {
            var hp = Convert.ToDouble(target!.GetProperty("HP"), CultureInfo.InvariantCulture) - 1;
            target.SetProperty("HP", hp);
            context.Events.Publish(new GameEvent(
                "DamageTaken",
                $"Object '{item.Id}' took collision damage: HP = {hp}.",
                new Dictionary<string, object?>
                {
                    ["objectId"] = item.Id,
                    ["hp"] = hp
                }));
            _ = hp > 0 || Flow.Once(() => Destroy(context, item));
        });
    }

    private static void Destroy(GameRuleContext context, IGameItem item)
    {
        context.Destroyed.MarkDestroyed(item.Id);
        context.Events.Publish(new GameEvent(
            "ObjectDestroyed",
            $"Object '{item.Id}' was destroyed by collision.",
            new Dictionary<string, object?> { ["objectId"] = item.Id }));
    }

    private static double Distance(GeometryPoint point, Vector2 origin) =>
        Math.Sqrt(Math.Pow(point.X - origin.X, 2) + Math.Pow(point.Y - origin.Y, 2));

    private static double Size(IGameItem item) =>
        Convert.ToDouble(
            item.Properties.GetValueOrDefault("CollisionSize")
                ?? item.Properties.GetValueOrDefault("Size")
                ?? 1.0,
            CultureInfo.InvariantCulture);

    private static Vector2 Velocity(IGameItem item)
    {
        var value = item.Properties.GetValueOrDefault("Velocity");
        return VelocityReaders[value is Vector2](value);
    }

    private static readonly IReadOnlyDictionary<bool, Func<object?, Vector2>> VelocityReaders =
        new Dictionary<bool, Func<object?, Vector2>>
        {
            [true] = value => (Vector2)value!,
            [false] = _ => Vector2.Zero,
        };

    private static Polygon Square(Vector2 center, double halfSize) =>
        new(new[]
        {
            new GeometryPoint(center.X - halfSize, center.Y - halfSize),
            new GeometryPoint(center.X + halfSize, center.Y - halfSize),
            new GeometryPoint(center.X + halfSize, center.Y + halfSize),
            new GeometryPoint(center.X - halfSize, center.Y + halfSize),
        });

    private sealed record LocatedItem(IGameItem Item, Vector2 Position);
}
