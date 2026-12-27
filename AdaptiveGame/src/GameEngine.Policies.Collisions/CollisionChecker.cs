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

        var points = new List<GeometryPoint>();
        foreach (var vertex in first.Vertices)
        {
            foreach (var (start, end) in second.Edges())
            {
                if (RayIntersectsEdge(new Ray(vertex, velocity), start, end, out var intersection))
                {
                    points.Add(intersection);
                }
            }
        }

        return points
            .Distinct()
            .ToArray();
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
        intersection = hits
            ? ray.StartPoint + (rayParameter * ray.Direction)
            : new GeometryPoint(0, 0);
        return hits;
    }
}
