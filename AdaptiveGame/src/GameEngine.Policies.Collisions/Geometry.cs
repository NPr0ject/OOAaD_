using GameEngine.Abstractions;

namespace GameEngine.Policies.Collisions;

/// <summary>Точка в евклидовой геометрии проверок пересечения.</summary>
public sealed record GeometryPoint(double X, double Y)
{
    public static GeometryPoint operator +(GeometryPoint left, GeometryPoint right) =>
        new(left.X + right.X, left.Y + right.Y);

    public static GeometryPoint operator -(GeometryPoint left, GeometryPoint right) =>
        new(left.X - right.X, left.Y - right.Y);

    public static GeometryPoint operator *(double scalar, GeometryPoint point) =>
        new(point.X * scalar, point.Y * scalar);

    /// <summary>Косое произведение (cross product) двух точек-векторов.</summary>
    public static double Cross(GeometryPoint first, GeometryPoint second) =>
        (first.X * second.Y) - (first.Y * second.X);

    public GeometryPoint Normalize()
    {
        var length = Math.Sqrt((X * X) + (Y * Y));
        return length > 1e-8 ? new GeometryPoint(X / length, Y / length) : this;
    }
}

/// <summary>Многоугольник как упорядоченный набор вершин.</summary>
public sealed class Polygon
{
    public Polygon(IEnumerable<GeometryPoint> vertices)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        Vertices = vertices.ToArray();
        Require.That(Vertices.Count > 0,
            () => new ArgumentException("Polygon must contain at least one vertex.", nameof(vertices)));
    }

    public IReadOnlyList<GeometryPoint> Vertices { get; }

    /// <summary>Рёбра полигона: пары (начало, конец) по замкнутому контуру.</summary>
    public IEnumerable<(GeometryPoint Start, GeometryPoint End)> Edges() =>
        Vertices.Select((vertex, index) => (vertex, Vertices[(index + 1) % Vertices.Count]));
}

/// <summary>Луч с нормализованным направлением.</summary>
public sealed class Ray
{
    public Ray(GeometryPoint startPoint, GeometryPoint direction)
    {
        ArgumentNullException.ThrowIfNull(startPoint);
        ArgumentNullException.ThrowIfNull(direction);
        StartPoint = startPoint;
        Direction = direction.Normalize();
    }

    public GeometryPoint StartPoint { get; }

    public GeometryPoint Direction { get; }
}
