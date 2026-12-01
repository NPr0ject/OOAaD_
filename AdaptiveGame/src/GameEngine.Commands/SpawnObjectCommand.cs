using GameEngine.Abstractions;

namespace GameEngine.Commands;

/// <summary>
/// Обобщённая команда появления объекта: мир, фабрика объекта, sink событий,
/// имя события и функция текста сообщения.
/// Игровая лексика (ship, meteor, fuel truck, ...) остаётся в policy-библиотеке,
/// поэтому ядро не знает конкретную игру (NFR-01, NFR-02).
/// </summary>
public sealed class SpawnObjectCommand : ICommand
{
    private readonly IGameObjectStore _objects;
    private readonly Func<IGameItem> _factory;
    private readonly IGameEventSink _events;
    private readonly string _eventType;
    private readonly Func<IGameItem, string> _messageFactory;

    public SpawnObjectCommand(
        IGameObjectStore objects,
        Func<IGameItem> factory,
        IGameEventSink events,
        string eventType,
        Func<IGameItem, string> messageFactory)
    {
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        _eventType = eventType;
        _messageFactory = messageFactory ?? throw new ArgumentNullException(nameof(messageFactory));
    }

    public void Execute()
    {
        var item = _factory();
        _objects.Add(item);
        _events.Publish(new GameEvent(
            _eventType,
            _messageFactory(item),
            new Dictionary<string, object?>
            {
                ["objectId"] = item.Id,
                ["type"] = item.Type
            }));
    }
}
