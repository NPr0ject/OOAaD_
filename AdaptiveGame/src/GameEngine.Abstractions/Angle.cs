namespace GameEngine.Abstractions;

/// <summary>
/// Точный угол в виде дроби k/n (полный оборот = 1). Значение хранится в
/// нормализованном виде: конструктор сокращает дробь на НОД и делает знаменатель
/// положительным, поэтому равные направления сравниваются и хэшируются одинаково
/// (2/4 и 1/2 — одно значение). Никакого float/double не вычисляется и не
/// хранится, поэтому нет дрейфа округления; <see cref="ToRadians"/> — единственное
/// место приближения, и только когда потребителю нужна тригонометрия.
/// </summary>
public readonly struct Angle : IEquatable<Angle>
{
    private readonly int _numerator;
    private readonly int _denominator;

    public Angle(int numerator, int denominator)
    {
        if (denominator == 0)
        {
            throw new ArgumentException("Angle denominator cannot be zero.", nameof(denominator));
        }

        // Знак знаменателя переносится на числитель: Math.Sign — это ±1 (ноль исключён выше).
        var sign = Math.Sign(denominator);
        numerator *= sign;
        denominator *= sign;

        // Деление на gcd == 1 — тождественная операция, поэтому ветвление не нужно.
        var gcd = Gcd(Math.Abs(numerator), denominator);
        _numerator = numerator / gcd;
        _denominator = denominator / gcd;
    }

    /// <summary>Числитель k, уже сокращённый.</summary>
    public int Numerator => _numerator;

    /// <summary>Знаменатель n: положительный и уже сокращённый.</summary>
    public int Denominator => _denominator;

    /// <summary>Нулевой угол: числитель равен нулю.</summary>
    public bool IsZero => _numerator == 0;

    /// <summary>
    /// (double)numerator / denominator * 2π; полный оборот = 1. Только для
    /// потребителей, которым нужна тригонометрия.
    /// </summary>
    public double ToRadians() =>
        (double)_numerator / _denominator * Math.PI * 2.0;

    public static Angle operator +(Angle left, Angle right) =>
        new(
            (left._numerator * right._denominator) + (right._numerator * left._denominator),
            left._denominator * right._denominator);

    public static Angle operator -(Angle value) =>
        new(-value._numerator, value._denominator);

    public static Angle operator -(Angle left, Angle right) => left + (-right);

    public static bool operator ==(Angle left, Angle right) => left.Equals(right);

    public static bool operator !=(Angle left, Angle right) => !left.Equals(right);

    public bool Equals(Angle other) =>
        _numerator == other._numerator && _denominator == other._denominator;

    public override bool Equals(object? obj) => obj is Angle other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_numerator, _denominator);

    public override string ToString() => $"{_numerator} / {_denominator}";

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return a;
    }
}
