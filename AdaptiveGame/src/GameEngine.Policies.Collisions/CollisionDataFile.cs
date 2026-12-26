using System.Globalization;
using GameEngine.Abstractions;

namespace GameEngine.Policies.Collisions;

/// <summary>
/// Файловое хранилище подготовленных данных коллизий (ТЗ №3, формат
/// референс-репозитория): текстовый файл, по строке на вектор
/// <c>x y vx vy</c>. Данные загружаются в память один раз, проверка пары —
/// O(1) по числу векторов и не зависит от формы объектов.
/// </summary>
public static class CollisionDataFile
{
    /// <summary>Сохраняет векторы в текстовый файл: строка «x y vx dy» на вектор.</summary>
    public static void Save(string path, IReadOnlyList<int[]> vectors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(vectors);

        var lines = vectors.Select(FormatVector).ToArray();
        File.WriteAllLines(path, lines);
    }

    /// <summary>Загружает векторы из текстового файла в память.</summary>
    public static IReadOnlyList<int[]> Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Collision data file not found.", path);
        }

        return File.ReadAllLines(path)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(ParseVector)
            .ToArray();
    }

    private static string FormatVector(int[] vector)
    {
        RequireVectorLength(vector.Length, () => new ArgumentException(
            "Collision vector must have exactly 4 components [x, y, vx, vy].", nameof(vector)));

        return string.Create(CultureInfo.InvariantCulture,
            $"{vector[0]} {vector[1]} {vector[2]} {vector[3]}");
    }

    private static int[] ParseVector(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        RequireVectorLength(parts.Length, () => new FormatException(
            $"Collision data line '{line}' must contain 4 integers [x, y, vx, vy]."));

        return parts.Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
    }

    private static void RequireVectorLength(int count, Func<Exception> error)
    {
        if (count != 4)
        {
            throw error();
        }
    }
}
