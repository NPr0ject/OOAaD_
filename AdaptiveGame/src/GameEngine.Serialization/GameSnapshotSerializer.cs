using System.Text.Json;

namespace GameEngine.Serialization;

public static class GameSnapshotSerializer
{
    public static string ToJson(GameSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return JsonSerializer.Serialize(snapshot, SnapshotJson.Options);
    }

    public static GameSnapshot FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<GameSnapshot>(json, SnapshotJson.Options)
            ?? throw new InvalidOperationException("Snapshot JSON deserialized to null.");
    }

    public static void SaveToFile(string path, GameSnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        File.WriteAllText(path, ToJson(snapshot));
    }

    public static GameSnapshot LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return FromJson(File.ReadAllText(path));
    }

    public static async Task SaveToFileAsync(
        string path,
        GameSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await File.WriteAllTextAsync(path, ToJson(snapshot), cancellationToken);
    }

    public static async Task<GameSnapshot> LoadFromFileAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var json = await File.ReadAllTextAsync(path, cancellationToken);
        return FromJson(json);
    }
}
