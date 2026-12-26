namespace GameEngine.Abstractions;

internal static class GameItemReference
{
    internal static IGameItem Resolve(IGameObjectStore objects, object? value) => value switch
    {
        IGameItem item => item,
        string id => objects.Find(id)
            ?? throw new KeyNotFoundException($"Game item '{id}' was not found."),
        _ => throw new ArgumentException(
            $"Expected IGameItem or item id, got '{value?.GetType().FullName ?? "null"}'.",
            nameof(value))
    };
}
