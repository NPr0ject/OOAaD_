using GameEngine.Abstractions;

namespace GameEngine.Commands;

public sealed class StartGameCommand : ICommand
{
    private readonly IGameState _state;
    private readonly IGameEventSink _events;
    private readonly GameDefinition _definition;

    public StartGameCommand(
        IGameState state,
        IGameEventSink events,
        GameDefinition definition)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
    }

    public void Execute()
    {
        // Повторный старт — no-op: статус Running сохраняется, событие не публикуется.
        _ = _state.Status == GameStatus.Running || Flow.Once(Start);
    }

    private void Start()
    {
        Require.That(_definition.Teams.Count > 0, () => new CommandRejectedException(
            $"Game '{_definition.Id}' cannot start without teams."));

        _state.Status = GameStatus.Running;
        _events.Publish(new GameEvent(
            "GameStarted",
            $"Game '{_definition.Id}' started.",
            new Dictionary<string, object?>
            {
                ["gameId"] = _definition.Id,
                ["tick"] = _state.Tick
            }));
    }
}

public sealed class ShowStartCommand : ICommand
{
    private readonly IGameEventSink _events;

    public ShowStartCommand(IGameEventSink events)
    {
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public void Execute()
    {
        _events.Publish(new GameEvent(
            "ShowStart",
            "Client was notified about game start."));
    }
}

public sealed class TickCommand : ICommand
{
    private readonly IGameState _state;
    private readonly IGameEventSink _events;

    public TickCommand(IGameState state, IGameEventSink events)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public void Execute()
    {
        _state.Tick++;
        _events.Publish(new GameEvent(
            "TickCompleted",
            $"Tick {_state.Tick} completed.",
            new Dictionary<string, object?> { ["tick"] = _state.Tick }));
    }
}
