using GameEngine.Abstractions;

namespace GameEngine.Commands;

/// <summary>
/// Макрокоманда, состав которой задаётся спецификацией в scope: по ключу
/// <c>{specKey}.Config</c> разрешается список имён шагов, затем каждая команда
/// разрешается по своему имени с теми же аргументами и исполняется как
/// <see cref="MacroCommand"/>. Аналог стратегии «имя спецификации → состав» из
/// лекции: состав действия меняется регистрацией конфигурации, без правки кода
/// команды (OCP).
/// </summary>
public sealed class SpecMacroCommand : ICommand
{
    private readonly IScope _scope;
    private readonly string _specKey;
    private readonly object[] _args;

    public SpecMacroCommand(IScope scope, string specKey, params object[] args)
    {
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        ArgumentException.ThrowIfNullOrWhiteSpace(specKey);
        _specKey = specKey;
        _args = args ?? throw new ArgumentNullException(nameof(args));
    }

    public void Execute()
    {
        var names = _scope.Resolve(_specKey + ".Config") as IReadOnlyList<string>
            ?? throw new InvalidOperationException(
                $"Dependency '{_specKey}.Config' did not resolve to a list of command names.");

        var steps = names
            .Select(name => _scope.Resolve(name, _args) as ICommand
                ?? throw new InvalidOperationException(
                    $"Dependency '{name}' from '{_specKey}.Config' did not resolve to {nameof(ICommand)}."))
            .ToArray();

        new MacroCommand(steps).Execute();
    }
}
