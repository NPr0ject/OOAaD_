using GameServer.Strategies;
using Xunit;

namespace GameServer.Tests;

/// <summary>
/// ТЗ №3: подготовленные данные коллизий сохраняются в файл и загружаются
/// в оперативную память без потерь.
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
        var path = Path.Combine(Path.GetTempPath(), $"collision-{Guid.NewGuid():N}.bin");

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
    public void Empty_dataset_roundtrips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"collision-empty-{Guid.NewGuid():N}.bin");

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
    public void Vector_with_wrong_component_count_is_rejected()
    {
        var path = Path.Combine(Path.GetTempPath(), $"collision-bad-{Guid.NewGuid():N}.bin");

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
    public void Missing_file_throws()
    {
        Assert.Throws<FileNotFoundException>(() =>
            CollisionDataFile.Load(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.bin")));
    }
}
