using GameEngine.Abstractions;

namespace GameEngine.Commands;

public sealed class NotifyCommand : ICommand
{
    private readonly IGameEventSink _events;
    private readonly GameEvent _event;

    public NotifyCommand(IGameEventSink events, GameEvent gameEvent)
    {
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _event = gameEvent ?? throw new ArgumentNullException(nameof(gameEvent));
    }

    public void Execute() => _events.Publish(_event);
}
