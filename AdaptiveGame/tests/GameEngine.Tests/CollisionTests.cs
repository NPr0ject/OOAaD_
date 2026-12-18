using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.IoC;
using GameEngine.Policies.Collisions;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Коллизии»: генератор данных по сетке, проверка пересечения луча и
/// ребра, команды проверки пары и области.
/// </summary>
public sealed class CollisionTests
{
    private static GeometryPoint ToPoint(Vector2 vector) => new(vector.X, vector.Y);
    private static Polygon Square(double x, double y) => new(new[]
    {
        new GeometryPoint(x, y),
        new GeometryPoint(x + 1, y),
        new GeometryPoint(x + 1, y + 1),
        new GeometryPoint(x, y + 1)
    });

    [Fact]
    public void Ray_hits_edge_and_reports_point()
    {
        var hit = CollisionChecker.RayIntersectsEdge(
            new Ray(new GeometryPoint(0.5, -1), new GeometryPoint(0, 1)),
            new GeometryPoint(0, 0),
            new GeometryPoint(1, 0),
            out var intersection);

        Assert.True(hit);
        Assert.Equal(0.5, intersection.X, 9);
        Assert.Equal(0, intersection.Y, 9);
    }

    [Fact]
    public void Ray_parallel_to_edge_does_not_hit()
    {
        var hit = CollisionChecker.RayIntersectsEdge(
            new Ray(new GeometryPoint(0, 0), new GeometryPoint(1, 0)),
            new GeometryPoint(0, 1),
            new GeometryPoint(1, 1),
            out _);

        Assert.False(hit);
    }

    [Fact]
    public void Moving_polygon_overlapping_other_reports_intersections()
    {
        var intersections = CollisionChecker.FindIntersections(
            Square(0.5, -0.5),
            Square(0, 0),
            new GeometryPoint(0, 1));

        Assert.NotEmpty(intersections);
    }

    [Fact]
    public void Generator_produces_requested_vectors_deterministically()
    {
        var first = new CollisionDataGenerator(
            () => Square(0, 0),
            () => Square(5, 5),
            () => new GameRandom(42),
            dataSize: 3,
            fieldSize: 50);

        var second = new CollisionDataGenerator(
            () => Square(0, 0),
            () => Square(5, 5),
            () => new GameRandom(42),
            dataSize: 3,
            fieldSize: 50);

        var vectors = first.GenerateCollisionData();

        Assert.Equal(3, vectors.Count);
        Assert.All(vectors, vector => Assert.Equal(4, vector.Length));
        Assert.Equal(
            CollisionDataGenerator.Digest(vectors),
            CollisionDataGenerator.Digest(second.GenerateCollisionData()));
    }

    [Fact]
    public void CheckCollisionCommand_reports_hit_between_items()
    {
        var events = new InMemoryGameEventSink();
        var world = new GameWorld();
        var first = new GameItem("a", "block", new Dictionary<string, object?>
        {
            ["Position"] = new Vector2(1, 0)
        });
        var second = new GameItem("b", "block", new Dictionary<string, object?>
        {
            ["Position"] = Vector2.Zero
        });
        world.Add(first);
        world.Add(second);

        // Вектор [1, 0, 0, 1] — относительное смещение (1, 0) совпадает.
        new CheckCollisionCommand(
            world,
            events,
            first,
            second,
            item => ToPoint((Vector2)item.Properties["Position"]!),
            new[] { new[] { 1, 0, 0, 1 } },
            onCollision: (f, s) => world.MarkDestroyed(s.Id)).Execute();

        Assert.Contains(events.Events, e => e.Type == "CollisionDetected");
        Assert.True(world.IsDestroyed("b"));
    }

    [Fact]
    public void CheckCollisionCommand_ignores_miss()
    {
        var events = new InMemoryGameEventSink();
        var world = new GameWorld();
        var first = new GameItem("a", "block", new Dictionary<string, object?>
        {
            ["Position"] = new Vector2(10, 10)
        });
        var second = new GameItem("b", "block", new Dictionary<string, object?>
        {
            ["Position"] = Vector2.Zero
        });
        world.Add(first);
        world.Add(second);

        new CheckCollisionCommand(
            world,
            events,
            first,
            second,
            item => ToPoint((Vector2)item.Properties["Position"]!),
            new[] { new[] { 1, 0, 0, 1 } }).Execute();

        Assert.DoesNotContain(events.Events, e => e.Type == "CollisionDetected");
    }

    [Fact]
    public void Area_check_resolves_neighbors_from_scope()
    {
        var events = new InMemoryGameEventSink();
        var scope = GameScopes.New();
        var world = new GameWorld();
        var item = new GameItem("a", "block", new Dictionary<string, object?>
        {
            ["Position"] = new Vector2(1, 1)
        });
        var neighbor = new GameItem("b", "block", new Dictionary<string, object?>
        {
            ["Position"] = new Vector2(1, 2)
        });
        world.Add(item);
        world.Add(neighbor);

        scope.Register(
            $"Collision.Nearby.{(int)Math.Floor(1 / 8.0)}.{(int)Math.Floor(1 / 8.0)}",
            _ => new[] { neighbor });
        scope.Register("Collision.Check", args => new CheckCollisionCommand(
            world,
            events,
            (IGameItem)args[0],
            (IGameItem)args[1],
            probe => ToPoint((Vector2)probe.Properties["Position"]!),
            new[] { new[] { 0, -1, 0, 0 } },
            (f, s) => world.MarkDestroyed(s.Id)));

        new CheckCollisionAreaCommand(
            scope,
            world,
            item,
            probe => ToPoint((Vector2)probe.Properties["Position"]!),
            cellSize: 8).Execute();

        Assert.Contains(events.Events, e => e.Type == "CollisionDetected");
        Assert.True(world.IsDestroyed("b"));
    }

    [Fact]
    public void Pair_key_is_order_independent()
    {
        Assert.Equal(
            CollisionDataGenerator.KeyFor("Ship", "Asteroid"),
            CollisionDataGenerator.KeyFor("Asteroid", "Ship"));
        Assert.StartsWith("Collision.", CollisionDataGenerator.KeyFor("A", "B"));
    }
}
