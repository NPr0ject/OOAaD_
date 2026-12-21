using GameEngine.Abstractions;

namespace GameEngine.Runtime;

public sealed record GameBuildResult(
    GameDefinition Definition,
    IGameWorld World,
    IScope Scope,
    GameSession Session,
    ICommand InitializationCommand)
{
    internal Func<string, string, ICapabilityArgumentValidator?>? ArgumentValidator { get; init; }

    public string? ValidateArguments(string objectId, string key, IReadOnlyDictionary<string, object?> arguments)
    {
        var item = World.Find(objectId);
        var validator = item is null ? null : ArgumentValidator?.Invoke(item.Type, key);
        if (validator is not null)
        {
            return validator.ValidateArguments(arguments);
        }
        return arguments.Count == 0 ? null : "No named arguments declared for this object and command.";
    }
}
