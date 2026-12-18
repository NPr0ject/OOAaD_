using GameEngine.Abstractions;

namespace GameEngine.Commands;

/// <summary>
/// Намерение клиента. Команда не знает, что такое корабль/танк/конь:
/// она резолвит capability из текущего scope.
/// </summary>
public sealed class IntentMoveForwardCommand : ICommand
{
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;
    private readonly string _capability;

    private readonly ICommandResolver _resolver;

    public IntentMoveForwardCommand(
        IGameItem item,
        IGameEventSink events,
        ICommandResolver resolver,
        string capability = "Movement")
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        _capability = capability;
    }

    public void Execute() =>
        IntentExecutor.Execute(_resolver, _capability, _item, "move-forward", _events);
}

public sealed class IntentShootCommand : ICommand
{
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;
    private readonly string _capability;

    private readonly ICommandResolver _resolver;

    public IntentShootCommand(
        IGameItem item,
        IGameEventSink events,
        ICommandResolver resolver,
        string capability = "Shoot")
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        _capability = capability;
    }

    public void Execute() =>
        IntentExecutor.Execute(_resolver, _capability, _item, "shoot", _events);
}

public sealed class IntentTurnCommand : ICommand
{
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;
    private readonly string _capability;

    private readonly ICommandResolver _resolver;

    public IntentTurnCommand(
        IGameItem item,
        IGameEventSink events,
        ICommandResolver resolver,
        string capability = "Turn")
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        _capability = capability;
    }

    public void Execute() =>
        IntentExecutor.Execute(_resolver, _capability, _item, "turn", _events);
}

internal static class IntentExecutor
{
    public static void Execute(
        ICommandResolver resolver,
        string capability,
        IGameItem item,
        string actionName,
        IGameEventSink events)
    {
        ICommand command;
        try
        {
            command = resolver.Resolve(capability, item);
        }
        catch (InvalidOperationException exception)
        {
            Reject(events, actionName, exception.Message);
            return;
        }

        try
        {
            command.Execute();
        }
        catch (CommandRejectedException exception)
        {
            Reject(events, actionName, exception.Message);
        }
    }

    private static void Reject(IGameEventSink events, string action, string reason) =>
        new RejectActionCommand(events, action, reason).Execute();
}
