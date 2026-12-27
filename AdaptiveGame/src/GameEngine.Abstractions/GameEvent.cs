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
    // Тики исполняются на потоке насоса/воркера, а HTTP-запросы читают ленту
    // concurrently: добавление и снимок защищены замком.
    private readonly object _gate = new();
    private readonly List<GameEvent> _events = new();

    public IReadOnlyList<GameEvent> Events => _events;

    public void Publish(GameEvent gameEvent)
    {
        ArgumentNullException.ThrowIfNull(gameEvent);
        lock (_gate)
        {
            _events.Add(gameEvent);
        }
    }

    /// <summary>Потокобезопасный снимок ленты: последовательные индексы устойчивы,
    /// лента только дописывается, поэтому позиция элемента — его номер.</summary>
    public IReadOnlyList<GameEvent> CopyEvents()
    {
        lock (_gate)
        {
            return _events.ToArray();
        }
    }

    public bool Contains(string type) =>
        _events.Any(e => string.Equals(e.Type, type, StringComparison.OrdinalIgnoreCase));

    public void Clear() => _events.Clear();
}
