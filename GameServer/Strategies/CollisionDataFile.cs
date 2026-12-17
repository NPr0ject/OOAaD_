namespace GameServer.Strategies;

/// <summary>
/// Файловое хранилище данных коллизий (ТЗ №3): набор векторов [x, y, dx, dy]
/// для пары объектов пишется в бинарный файл и загружается в оперативную
/// память. Проверка коллизии по загруженным данным не зависит от формы
/// объектов — O(1) на пару.
/// Формат: int32 count, затем для каждого вектора 4 × int32.
/// </summary>
public static class CollisionDataFile
{
    public static void Save(string path, IReadOnlyList<int[]> vectors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(vectors);

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);

        writer.Write(vectors.Count);
        foreach (var vector in vectors)
        {
            if (vector.Length != 4)
            {
                throw new ArgumentException(
                    "Collision vector must have exactly 4 components [x, y, dx, dy].",
                    nameof(vectors));
            }

            foreach (var component in vector)
            {
                writer.Write(component);
            }
        }
    }

    public static IReadOnlyList<int[]> Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Collision data file not found.", path);
        }

        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);

        var count = reader.ReadInt32();
        var vectors = new List<int[]>(count);
        for (var index = 0; index < count; index++)
        {
            vectors.Add(new[]
            {
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32(),
                reader.ReadInt32()
            });
        }

        return vectors;
    }
}
