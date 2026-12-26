using GameEngine.Abstractions;

namespace GameEngine.Commands;

public sealed class RejectActionCommand : ICommand
{
    private readonly IGameEventSink _events;
    private readonly string _action;
    private readonly string _reason;

    public RejectActionCommand(IGameEventSink events, string action, string reason)
    {
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _action = action ?? throw new ArgumentNullException(nameof(action));
        _reason = reason ?? throw new ArgumentNullException(nameof(reason));
    }

    public void Execute()
    {
        _events.Publish(new GameEvent(
            "ActionRejected",
            $"Action '{_action}' rejected: {_reason}",
            new Dictionary<string, object?>
            {
                ["action"] = _action,
                ["reason"] = _reason
            }));
    }
}
