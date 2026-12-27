using System.Security.Cryptography;
using System.Text;
using GameEngine.Abstractions;

namespace GameEngine.Policies.Collisions;

/// <summary>
/// Детерминированный генератор данных коллизий для пары форм: перебирает смещения
/// и скорости по сетке поля, пока не наберёт <paramref name="dataSize"/> векторов
/// (позиция пересечения + скорость), либо не исчерпает попытки. Использует
/// <see cref="GameRandom"/> мира, поэтому последовательность воспроизводима и
/// входит в snapshot.
/// </summary>
public sealed class CollisionDataGenerator
{
    private readonly Func<Polygon> _firstShape;
    private readonly Func<Polygon> _secondShape;
    private readonly Func<GameRandom> _random;
    private readonly int _dataSize;
    private readonly int _fieldSize;
    private readonly int _maxTries;

    public CollisionDataGenerator(
        Func<Polygon> firstShape,
        Func<Polygon> secondShape,
        Func<GameRandom> random,
        int dataSize,
        int fieldSize,
        int maxTries = 1000)
    {
        _firstShape = firstShape ?? throw new ArgumentNullException(nameof(firstShape));
        _secondShape = secondShape ?? throw new ArgumentNullException(nameof(secondShape));
        _random = random ?? throw new ArgumentNullException(nameof(random));
        Require.That(dataSize > 0,
            () => new ArgumentOutOfRangeException(nameof(dataSize), "Data size must be positive."));
        Require.That(fieldSize > 0,
            () => new ArgumentOutOfRangeException(nameof(fieldSize), "Field size must be positive."));

        _dataSize = dataSize;
        _fieldSize = fieldSize;
        _maxTries = maxTries;
    }

    /// <summary>Векторы коллизий вида [x, y, dx, dy].</summary>
    public IReadOnlyList<int[]> GenerateCollisionData()
    {
        var first = _firstShape();
        var second = _secondShape();
        var random = _random();
        var vectors = new List<int[]>();
        var tries = 0;

        while (vectors.Count < _dataSize && tries < _maxTries)
        {
            var offset = GeneratePoint(random, _fieldSize);
            var velocity = GeneratePoint(random, Math.Max(1, _fieldSize / 5));
            var shifted = new Polygon(first.Vertices.Select(vertex => vertex + offset));

            var intersections = CollisionChecker.FindIntersections(shifted, second, velocity);
            vectors.AddRange(intersections.Take(1).Select(point => new[]
            {
                (int)point.X,
                (int)point.Y,
                (int)velocity.X,
                (int)velocity.Y
            }));

            tries++;
        }

        return vectors;
    }

    public static GeometryPoint GeneratePoint(GameRandom random, int range)
    {
        ArgumentNullException.ThrowIfNull(random);
        return new GeometryPoint(
            random.NextInt(-range, range + 1),
            random.NextInt(-range, range + 1));
    }

    /// <summary>
    /// Ключ регистрации набора коллизий пары типов объектов:
    /// <c>Collision.<first>.<second></c> в порядке сортировки имён,
    /// поэтому пара даёт один и тот же ключ независимо от порядка обхода.
    /// </summary>
    public static string KeyFor(string firstType, string secondType)
    {
        // Сортировка пары по порядку кодов даёт тот же порядок, что и
        // сравнение CompareOrdinal <= 0, без ветвления.
        var types = new[] { firstType, secondType };
        Array.Sort(types, StringComparer.Ordinal);
        return $"Collision.{types[0]}.{types[1]}";
    }

    /// <summary>Канонический дайджест набора векторов — для сопоставления данных.</summary>
    public static string Digest(IEnumerable<int[]> vectors)
    {
        var json = string.Join(
            ";",
            vectors.Select(vector => string.Join(",", vector)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }
}
