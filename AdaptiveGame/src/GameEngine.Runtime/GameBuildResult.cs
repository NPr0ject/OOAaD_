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

    internal Func<string, IReadOnlyList<string>>? CommandCatalog { get; init; }

    /// <summary>Список capability-команд, доступных объекту данного типа.</summary>
    public IReadOnlyList<string> CommandsFor(string type) =>
        CommandCatalog?.Invoke(type) ?? Array.Empty<string>();

    public string? ValidateArguments(string objectId, string key, IReadOnlyDictionary<string, object?> arguments)
    {
        var item = World.Find(objectId);
        var validator = ArgumentValidatorLookup[item is null](this, item!, key);

        // Null-вердикт валидатора означает «аргументы корректны»; путь без
        // валидатора — только когда его нет вовсе.
        return ArgumentValidations[validator is not null](validator, arguments);
    }

    /// <summary>
    /// Валидатор объявлен только у объектов с capability: у неизвестного
    /// объекта его нет, аргументы проверять нечем.
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Func<GameBuildResult, IGameItem, string, ICapabilityArgumentValidator?>> ArgumentValidatorLookup =
        new Dictionary<bool, Func<GameBuildResult, IGameItem, string, ICapabilityArgumentValidator?>>
        {
            // Неизвестный объект: валидатора нет.
            [true] = (_, _, _) => null,

            // Известный объект: валидатор берётся у типа объекта и ключа команды.
            [false] = (result, item, key) => result.ArgumentValidator?.Invoke(item.Type, key),
    };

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

    private static readonly IReadOnlyDictionary<bool,
        Func<ICapabilityArgumentValidator?, IReadOnlyDictionary<string, object?>, string?>> ArgumentValidations =
        new Dictionary<bool, Func<ICapabilityArgumentValidator?, IReadOnlyDictionary<string, object?>, string?>>
        {
            [true] = (validator, arguments) => validator!.ValidateArguments(arguments),
            [false] = (_, arguments) => MissingArgumentsReasons[arguments.Count == 0](arguments),
        };
}
