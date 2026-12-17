using GameEngine.Abstractions;

namespace GameEngine.Commands;

/// <summary>
/// Команда из делегата: обобщённая обёртка произвольного действия для
/// композиций и тестов. Соответствует DelegateCommand из референс-репозитория.
/// </summary>
public sealed class DelegateCommand : ICommand
{
    private readonly Action _action;

    public DelegateCommand(Action action)
    {
        _action = action ?? throw new ArgumentNullException(nameof(action));
    }

    public void Execute() => _action();
}
