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
        var parameters = _command.Parameters.Skip(1);
        foreach (var name in arguments.Keys)
        {
            if (!parameters.Any(p => p.Name == name))
            {
                return $"Unknown argument '{name}'.";
            }
        }

        foreach (var parameter in parameters)
        {
            if (!arguments.TryGetValue(parameter.Name, out var value))
            {
                if (parameter.DefaultValue is null)
                {
                    return $"Missing argument '{parameter.Name}'.";
                }
                continue;
            }

            var valid = parameter.TypeName switch
            {
                "Number" => value is int or long || value is double d && double.IsFinite(d),
                "String" => value is string,
                "Boolean" => value is bool,
                "Vector2" => value is Vector2 v && double.IsFinite(v.X) && double.IsFinite(v.Y),
                _ => false
            };
            if (!valid)
            {
                return $"Expected {parameter.TypeName} for '{parameter.Name}'.";
            }
        }
        return null;
    }

    public ICommand Create(GameCommandContext context, IGameItem item, object[] arguments) =>
        new DslCommand(_command, context, arguments, _commands, _objectTypes);
}
