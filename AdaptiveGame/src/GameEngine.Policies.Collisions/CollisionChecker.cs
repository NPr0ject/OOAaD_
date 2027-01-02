using GameEngine.Abstractions;

namespace GameEngine.Policies.Collisions;

/// <summary>
/// Проверка пересечений: лучи из вершин первого полигона по вектору скорости
/// против рёбер второго полигона. Точки пересечения уникальны, поэтому повторные
/// вершины не порождают дубликаты.
/// </summary>
public static class CollisionChecker
{
    public static IReadOnlyList<GeometryPoint> FindIntersections(
        Polygon first,
        Polygon second,
        GeometryPoint velocity)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        // Каждый луч из вершины первого полигона проверяется против рёбер
        // второго: порядок перебора — вершины внешним перечислением.
        return first.Vertices
            .SelectMany(vertex => second.Edges(), (vertex, edge) => (Vertex: vertex, Edge: edge))
            .Select(pair => Intersect(new Ray(pair.Vertex, velocity), pair.Edge.Start, pair.Edge.End))
            .Where(hit => hit.Hits)
            .Select(hit => hit.Point)
            .Distinct()
            .ToArray();
    }

    private static (bool Hits, GeometryPoint Point) Intersect(
        Ray ray, GeometryPoint edgeStart, GeometryPoint edgeEnd)
    {
        var hits = RayIntersectsEdge(ray, edgeStart, edgeEnd, out var intersection);
        return (hits, intersection);
    }

    public static bool RayIntersectsEdge(
        Ray ray,
        GeometryPoint edgeStart,
        GeometryPoint edgeEnd,
        out GeometryPoint intersection)
    {
        ArgumentNullException.ThrowIfNull(ray);
        intersection = new GeometryPoint(0, 0);

        var edgeVector = edgeEnd - edgeStart;
        var determinant = GeometryPoint.Cross(ray.Direction, edgeVector);
        var edgeOffset = edgeStart - ray.StartPoint;
        var rayParameter = GeometryPoint.Cross(edgeOffset, edgeVector) / determinant;
        var edgeParameter = GeometryPoint.Cross(edgeOffset, ray.Direction) / determinant;

        // Вырожденный случай (почти параллельные луч и ребро) отсеивается
        // первым операндом &&, поэтому параметры вычислять заранее безопасно.
        var hits = Math.Abs(determinant) >= 1e-6 &&
                   rayParameter >= 0 &&
                   edgeParameter >= 0 &&
                   edgeParameter <= 1;
        var point = new GeometryPoint(0, 0);
        _ = hits && Flow.Once(() => point = ray.StartPoint + (rayParameter * ray.Direction));
        intersection = point;
        return hits;
    }
}
