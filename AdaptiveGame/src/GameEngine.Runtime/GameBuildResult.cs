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
        var validator = item switch
        {
            // Валидатор объявлен только у объектов с capability: у неизвестного
            // объекта его нет, аргументы проверять нечем.
            null => null,
            _ => ArgumentValidator?.Invoke(item.Type, key),
        };
        return validator switch
        {
            not null => validator.ValidateArguments(arguments),
            _ => MissingArgumentsReasons[arguments.Count == 0](arguments),
        };
    }

    /// <summary>
    /// Валидатора нет: пустые аргументы проходят, непустые отклоняются —
    /// связывать их не по чему.
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Func<IReadOnlyDictionary<string, object?>, string?>> MissingArgumentsReasons =
        new Dictionary<bool, Func<IReadOnlyDictionary<string, object?>, string?>>
        {
            [true] = _ => null,
            [false] = _ => "No named arguments declared for this object and command.",
        };
}
