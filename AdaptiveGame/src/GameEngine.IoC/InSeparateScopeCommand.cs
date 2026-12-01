using GameEngine.Abstractions;

namespace GameEngine.IoC;

/// <summary>Выполняет команду в отдельном scope и гарантированно возвращает старый.</summary>
public sealed class InSeparateScopeCommand : ICommand
{
    private readonly IScope _scope;
    private readonly ICommand _command;

    public InSeparateScopeCommand(IScope scope, ICommand command)
    {
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _command = command ?? throw new ArgumentNullException(nameof(command));
    }

    public void Execute()
    {
        var previous = GameScopes.Current;
        GameScopes.CurrentSet(_scope);
        try
        {
            _command.Execute();
        }
        finally
        {
            GameScopes.CurrentSet(previous);
        }
    }
}
