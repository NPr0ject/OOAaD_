using GameEngine.Policies.Collisions;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// ТЗ №3, формат референс-репозитория: данные коллизий хранятся в текстовом
/// файле, по строке на вектор «x y vx vy», и загружаются в память.
/// </summary>
public sealed class CollisionDataFileTests
{
    [Fact]
    public void Save_and_load_roundtrip_preserves_vectors()
    {
        var vectors = new List<int[]>
        {
            new[] { 1, 2, 3, 4 },
            new[] { -5, 0, 7, -1 },
            new[] { 100, -100, 0, 0 }
        };
        var path = Path.Combine(Path.GetTempPath(), $"collision-{Guid.NewGuid():N}.txt");

        try
        {
            CollisionDataFile.Save(path, vectors);
            var loaded = CollisionDataFile.Load(path);

            Assert.Equal(vectors.Count, loaded.Count);
            for (var index = 0; index < vectors.Count; index++)
            {
                Assert.Equal(vectors[index], loaded[index]);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Saved_file_uses_reference_text_format()
    {
        var path = Path.Combine(Path.GetTempPath(), $"collision-fmt-{Guid.NewGuid():N}.txt");

        try
        {
            CollisionDataFile.Save(path, new[] { new[] { 12, -5, 4, 1 } });
            var text = File.ReadAllText(path);

            // Формат референса: "x y vx vy", отрицательные числа без скобок.
            Assert.Contains("12 -5 4 1", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Empty_dataset_roundtrips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"collision-empty-{Guid.NewGuid():N}.txt");

        try
        {
            CollisionDataFile.Save(path, Array.Empty<int[]>());
            Assert.Empty(CollisionDataFile.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Wrong_component_count_is_rejected()
    {
        var path = Path.Combine(Path.GetTempPath(), $"collision-bad-{Guid.NewGuid():N}.txt");

        try
        {
            Assert.Throws<ArgumentException>(() =>
                CollisionDataFile.Save(path, new[] { new[] { 1, 2, 3 } }));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void Malformed_line_throws_format_exception()
    {
        var path = Path.Combine(Path.GetTempPath(), $"collision-malformed-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "1 2 3" + Environment.NewLine + "4 5 6 7");

        try
        {
            Assert.Throws<FormatException>(() => CollisionDataFile.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_file_throws()
    {
        Assert.Throws<FileNotFoundException>(() =>
            CollisionDataFile.Load(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.txt")));
    }
}
