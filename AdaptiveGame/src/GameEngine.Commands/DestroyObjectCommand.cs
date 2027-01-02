using GameEngine.Abstractions;

namespace GameEngine.Commands;

/// <summary>Macro: пометить объект уничтоженным → проверить условие победы.</summary>
public sealed class DestroyObjectCommand : ICommand
{
    private readonly ICommand _macro;

    /// <summary>
    /// Агрегат мира нужен только здесь: macro соединяет три узких контракта
    /// (<see cref="IDestroyedObjectSet"/>, <see cref="IGameState"/>,
    /// <see cref="IGameObjectStore"/>), а сами команды зависят от своей части.
    /// </summary>
    public DestroyObjectCommand(IGameWorld world, IGameItem item, IGameEventSink events)
        : this(world, item, events, LastTeamStanding.Instance) { }

    public DestroyObjectCommand(
        IGameWorld world, IGameItem item, IGameEventSink events, IWinCondition condition)
    {
        ArgumentNullException.ThrowIfNull(world);

        _macro = new MacroCommand(
            new MarkDestroyedCommand(world, item, events),
            new CheckWinConditionCommand(world, world, events, condition));
    }

    public void Execute() => _macro.Execute();
}

public sealed class MarkDestroyedCommand : ICommand
{
    private readonly IDestroyedObjectSet _destroyed;
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;

    public MarkDestroyedCommand(IDestroyedObjectSet destroyed, IGameItem item, IGameEventSink events)
    {
        _destroyed = destroyed ?? throw new ArgumentNullException(nameof(destroyed));
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public void Execute()
    {
        _destroyed.MarkDestroyed(_item.Id);
        _events.Publish(new GameEvent(
            "ObjectDestroyed",
            $"Object '{_item.Id}' was destroyed.",
            new Dictionary<string, object?>
            {
                ["objectId"] = _item.Id
            }));
    }
}

public sealed class CheckWinConditionCommand : ICommand
{
    private readonly IGameState _state;
    private readonly IGameObjectStore _objects;
    private readonly IGameEventSink _events;
    private readonly IWinCondition _condition;

    public CheckWinConditionCommand(
        IGameState state,
        IGameObjectStore objects,
        IGameEventSink events)
        : this(state, objects, events, LastTeamStanding.Instance) { }

    public CheckWinConditionCommand(
        IGameState state, IGameObjectStore objects, IGameEventSink events, IWinCondition condition)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _condition = condition ?? throw new ArgumentNullException(nameof(condition));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public void Execute()
    {
        // Победа проверяется только в состоянии Running: иначе тик ничего не завершает.
        string? winner = null;
        var shouldEnd = _state.Status == GameStatus.Running
            && _condition.TryFinish(_objects.Alive(), out winner);
        _ = shouldEnd && Flow.Once(() => new EndGameCommand(_state, _events, winner).Execute());
    }
}

public sealed class EndGameCommand : ICommand
{
    private readonly IGameState _state;
    private readonly IGameEventSink _events;
    private readonly string? _winnerTeam;

    public EndGameCommand(IGameState state, IGameEventSink events, string? winnerTeam)
    {
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _winnerTeam = winnerTeam;
    }

    public void Execute()
    {
        _state.Status = GameStatus.Finished;
        _state.WinnerTeam = _winnerTeam;
        _events.Publish(new GameEvent(
            "GameFinished",
            FinishMessages[_winnerTeam is null](_winnerTeam),
            new Dictionary<string, object?>
            {
                ["winner"] = _winnerTeam
            }));
    }

    private static readonly IReadOnlyDictionary<bool, Func<string?, string>> FinishMessages =
        new Dictionary<bool, Func<string?, string>>
        {
            [true] = _ => "Game finished without a winner.",
            [false] = winner => $"Game finished. Winner: '{winner}'.",
        };
}
