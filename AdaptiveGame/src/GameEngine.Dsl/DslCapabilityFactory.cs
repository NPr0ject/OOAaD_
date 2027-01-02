using GameEngine.Abstractions;

namespace GameEngine.Dsl;

/// <summary>
/// Фабрика DSL-capability. Знает объявленные параметры команды и отдаёт их через
/// <see cref="ICapabilityParameterDeclaration"/>: Runtime переносит имена в
/// <see cref="CapabilityDefinition.ParameterNames"/>, поэтому аргументы из
/// очереди связываются по именам, а не по порядку ключей словаря.
/// </summary>
internal sealed class DslCapabilityFactory : ICapabilityParameterDeclaration, ICapabilityArgumentValidator
{
    private readonly DslCommandDefinition _command;
    private readonly IReadOnlyDictionary<string, DslCommandDefinition> _commands;
    private readonly IReadOnlyDictionary<string, ObjectTypeDefinition> _objectTypes;

    public DslCapabilityFactory(
        DslCommandDefinition command,
        IReadOnlyDictionary<string, DslCommandDefinition> commands,
        IReadOnlyDictionary<string, ObjectTypeDefinition> objectTypes)
    {
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _objectTypes = objectTypes ?? throw new ArgumentNullException(nameof(objectTypes));
        ParameterNames = _command.Parameters
            .Select(parameter => parameter.Name)
            .ToArray();
    }

    public IReadOnlyList<string> ParameterNames { get; }

    public string? ValidateArguments(IReadOnlyDictionary<string, object?> arguments)
    {
        var parameters = _command.Parameters.Skip(1).ToArray();
        // Неизвестный аргумент, отсутствующий обязательный аргумент или неверный
        // тип значения: первой возвращается найденная проблема, null — всё корректно.
        // Предикат обязателен: без него FirstOrDefault вернёт первый элемент,
        // даже если он null, и оборвёт проверку остальных аргументов.
        var problems = arguments.Keys
            .Where(name => parameters.All(p => p.Name != name))
            .Select(name => $"Unknown argument '{name}'.")
            .Concat(parameters.Select(parameter => ArgumentProblem(arguments, parameter)));
        return problems.FirstOrDefault(problem => problem is not null);
    }

    // Отсутствующий аргумент со значением по умолчанию валидацию проходит.
    private static string? ArgumentProblem(
        IReadOnlyDictionary<string, object?> arguments,
        DslParameter parameter)
    {
        var present = arguments.TryGetValue(parameter.Name, out var value);
        return ArgumentPresence[present](value, parameter);
    }

    private static readonly IReadOnlyDictionary<bool, Func<object?, DslParameter, string?>> ArgumentPresence =
        new Dictionary<bool, Func<object?, DslParameter, string?>>
        {
            [true] = TypeProblem,
            [false] = MissingArgumentProblem,
        };

    private static string? MissingArgumentProblem(object? _, DslParameter parameter) =>
        DefaultRequirements[parameter.DefaultValue is null](parameter);

    private static readonly IReadOnlyDictionary<bool, Func<DslParameter, string?>> DefaultRequirements =
        new Dictionary<bool, Func<DslParameter, string?>>
        {
            [true] = parameter => $"Missing argument '{parameter.Name}'.",
            [false] = _ => null,
        };

    private static string? TypeProblem(object? value, DslParameter parameter) =>
        TypeCheckResults[ArgumentChecks.TryGetValue(parameter.TypeName, out var check) && check(value)](parameter);

    private static readonly IReadOnlyDictionary<bool, Func<DslParameter, string?>> TypeCheckResults =
        new Dictionary<bool, Func<DslParameter, string?>>
        {
            [true] = _ => null,
            [false] = parameter => $"Expected {parameter.TypeName} for '{parameter.Name}'.",
        };

    // Таблица проверок типов аргументов по имени типа DSL.
    private static readonly IReadOnlyDictionary<string, Func<object?, bool>> ArgumentChecks =
        new Dictionary<string, Func<object?, bool>>
        {
            ["Number"] = value => value is int or long || value is double d && double.IsFinite(d),
            ["String"] = value => value is string,
            ["Boolean"] = value => value is bool,
            ["Vector2"] = value => value is Vector2 v && double.IsFinite(v.X) && double.IsFinite(v.Y)
        };

    public ICommand Create(GameCommandContext context, IGameItem item, object[] arguments) =>
        new DslCommand(_command, context, arguments, _commands, _objectTypes);
}
