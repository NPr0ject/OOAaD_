using GameEngine.Abstractions;
using GameEngine.Commands;

namespace GameEngine.Policies.SpaceArena;

/// <summary>
/// Узкий порт проверки прав: политика решает, кому какие действия доступны.
/// Ядро команды знает только контракт, а не реализацию (DIP).
/// </summary>
public interface IUserAccessValidator
{
    /// <summary>Разрешено ли пользователю выполнять действие над объектом.</summary>
    bool CanExecute(string userId, string action, IGameItem item);
}

/// <summary>
/// Универсальная команда проверки прав пользователя на выполнение действия
/// (конспект: «универсальная команда для проверки прав… помещается в
/// макрокоманды»). Ставится первым шагом макрокоманды действия: при отказе
/// макрокоманда не выполняется. Валидатор приходит из policy-библиотеки.
/// </summary>
public sealed class CheckAccessCommand : ICommand
{
    private readonly IUserAccessValidator _validator;
    private readonly string _userId;
    private readonly string _action;
    private readonly IGameItem _item;
    private readonly IGameEventSink _events;

    public CheckAccessCommand(
        IUserAccessValidator validator,
        string userId,
        string action,
        IGameItem item,
        IGameEventSink events)
    {
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        _userId = userId;
        _action = action;
        _item = item ?? throw new ArgumentNullException(nameof(item));
        _events = events ?? throw new ArgumentNullException(nameof(events));
    }

    public void Execute()
    {
        // Отказ валидатора: событие фиксируется, макрокоманда отклоняется.
        _ = _validator.CanExecute(_userId, _action, _item) || Flow.Once(DenyAccess);
    }

    private void DenyAccess()
    {
        var reason = $"User '{_userId}' is not allowed to execute '{_action}' " +
            $"on object '{_item.Id}'.";
        _events.Publish(new GameEvent(
            "AccessDenied",
            reason,
            new Dictionary<string, object?>
            {
                ["userId"] = _userId,
                ["action"] = _action,
                ["objectId"] = _item.Id
            }));
        throw new CommandRejectedException(reason);
    }
}

/// <summary>
/// Базовый валидатор «каждый может всё» — замена на собственную политику прав
/// не меняет команды и макрокоманды (OCP).
/// </summary>
public sealed class AllowAllAccessValidator : IUserAccessValidator
{
    public bool CanExecute(string userId, string action, IGameItem item) => true;
}
