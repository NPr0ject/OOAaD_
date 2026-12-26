using GameEngine.Abstractions;

namespace GameEngine.Runtime;

/// <summary>Один владелец сессии, отдельный буфер на каждую попытку команды.</summary>
internal sealed class StepEventSink(IGameEventSink destination) : IGameEventSink
{
    private InMemoryGameEventSink? _pending;

    public InMemoryGameEventSink Begin()
    {
        if (_pending is not null)
        {
            throw new InvalidOperationException("A command is already executing in this session.");
        }

        return _pending = new InMemoryGameEventSink();
    }

    public void End() => _pending = null;

    public void Publish(GameEvent gameEvent) => (_pending ?? destination).Publish(gameEvent);
}
