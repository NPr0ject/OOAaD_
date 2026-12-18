namespace GameEngine.Abstractions;

public sealed record GameEvent(
    string Type,
    string Message,
    IReadOnlyDictionary<string, object?>? Data = null);

public interface IGameEventSink
{
    void Publish(GameEvent gameEvent);
}

public sealed class InMemoryGameEventSink : IGameEventSink
{
    private readonly List<GameEvent> _events = new();

    public IReadOnlyList<GameEvent> Events => _events;

    public void Publish(GameEvent gameEvent)
    {
        ArgumentNullException.ThrowIfNull(gameEvent);
        _events.Add(gameEvent);
    }

    public bool Contains(string type) =>
        _events.Any(e => string.Equals(e.Type, type, StringComparison.OrdinalIgnoreCase));

    public void Clear() => _events.Clear();
}
