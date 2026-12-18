using System.Globalization;

namespace GameEngine.Abstractions;

/// <summary>Двумерный вектор с double-компонентами.</summary>
public readonly record struct Vector2(double X, double Y)
{
    public static Vector2 Zero => new(0, 0);
    public static Vector2 UnitX => new(1, 0);
    public static Vector2 UnitY => new(0, 1);

    public double Length => Math.Sqrt((X * X) + (Y * Y));

    public Vector2 Normalized()
    {
        var length = Length;
        return length == 0 ? Zero : new Vector2(X / length, Y / length);
    }

    public static Vector2 operator +(Vector2 left, Vector2 right) =>
        new(left.X + right.X, left.Y + right.Y);

    public static Vector2 operator -(Vector2 left, Vector2 right) =>
        new(left.X - right.X, left.Y - right.Y);

    public static Vector2 operator *(Vector2 value, double factor) =>
        new(value.X * factor, value.Y * factor);

    public static Vector2 operator *(double factor, Vector2 value) => value * factor;

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"({X}, {Y})");
}
