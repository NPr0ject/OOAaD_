using GameEngine.Abstractions;

namespace GameEngine.Dsl;

/// <summary>
/// Результат компиляции DSL: описание игры плюс фабрики capability, которые
/// Runtime/Builder может зарегистрировать в game scope.
/// </summary>
public sealed class CompiledGame
{
    public CompiledGame(
        GameDefinition definition,
        IReadOnlyDictionary<string, DslCommandDefinition> commandDefinitions,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, CapabilityCommandFactory>> objectCapabilities,
        string? behaviorFingerprint = null)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        CommandDefinitions = commandDefinitions
            ?? throw new ArgumentNullException(nameof(commandDefinitions));
        ObjectCapabilities = objectCapabilities
            ?? throw new ArgumentNullException(nameof(objectCapabilities));
        BehaviorFingerprint = behaviorFingerprint;
    }

    public GameDefinition Definition { get; }

    public IReadOnlyDictionary<string, DslCommandDefinition> CommandDefinitions { get; }

    public string? BehaviorFingerprint { get; }

    /// <summary>objectType -> capability key -> factory.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, CapabilityCommandFactory>>
        ObjectCapabilities { get; }
}
