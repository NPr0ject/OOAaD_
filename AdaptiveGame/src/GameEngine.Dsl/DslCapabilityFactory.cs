using GameEngine.Abstractions;

namespace GameEngine.Dsl;

/// <summary>
/// Фабрика DSL-capability. Знает объявленные параметры команды и отдаёт их через
/// <see cref="ICapabilityParameterDeclaration"/>: Runtime переносит имена в
/// <see cref="CapabilityDefinition.ParameterNames"/>, поэтому аргументы из
/// очереди связываются по именам, а не по порядку ключей словаря.
/// </summary>
internal sealed class DslCapabilityFactory : ICapabilityParameterDeclaration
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

    public ICommand Create(GameCommandContext context, IGameItem item, object[] arguments) =>
        new DslCommand(_command, context, arguments, _commands, _objectTypes);
}
