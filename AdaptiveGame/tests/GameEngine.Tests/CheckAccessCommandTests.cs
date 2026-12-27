using GameEngine.Abstractions;
using GameEngine.Commands;
using GameEngine.Policies.SpaceArena;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Универсальная команда для проверки прав пользователя»: команда
/// проверки прав ставится в макрокоманду и отклоняет действие при отказе.
/// </summary>
public sealed class CheckAccessCommandTests
{
    private sealed class DenyAll : IUserAccessValidator
    {
        public bool CanExecute(string userId, string action, IGameItem item) => false;
    }

    private sealed class OnlyOwner : IUserAccessValidator
    {
        public bool CanExecute(string userId, string action, IGameItem item) =>
            string.Equals(item.Properties["Owner"]?.ToString(), userId, StringComparison.Ordinal);
    }

    [Fact]
    public void Allowed_action_passes()
    {
        var events = new InMemoryGameEventSink();
        var item = new GameItem("obj", "prop", new Dictionary<string, object?> { ["Owner"] = "p1" });

        new CheckAccessCommand(new OnlyOwner(), "p1", "Movement", item, events).Execute();

        Assert.DoesNotContain(events.Events, e => e.Type == "AccessDenied");
    }

    [Fact]
    public void Denied_action_throws_rejection_and_publishes_event()
    {
        var events = new InMemoryGameEventSink();
        var item = new GameItem("obj", "prop");

        Assert.Throws<CommandRejectedException>(() =>
            new CheckAccessCommand(new DenyAll(), "p1", "Movement", item, events).Execute());

        Assert.Contains(events.Events, e => e.Type == "AccessDenied");
    }

    [Fact]
    public void Access_check_blocks_macro_when_denied()
    {
        var events = new InMemoryGameEventSink();
        var executed = false;
        ICommand guardedAction = new DelegateCommand(() => executed = true);
        var item = new GameItem("obj", "prop");

        var macro = new MacroCommand(
            new CheckAccessCommand(new DenyAll(), "intruder", "Turn", item, events),
            guardedAction);

        Assert.Throws<CommandRejectedException>(macro.Execute);
        Assert.False(executed);
    }
}
