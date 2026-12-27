using GameEngine.Abstractions;

namespace GameEngine.Serialization;

public static class MigrationCompatibility
{
    public static void EnsureCompatible(
        GameSnapshot snapshot,
        GameDefinition target,
        MigrationMode mode,
        MigrationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(target);

        // Идентичные определения совместимы в любом режиме: проверки не нужны.
        CompatibilityChecks[string.Equals(
            snapshot.GameDefinitionHash, target.Hash, StringComparison.Ordinal)](
                snapshot, target, mode, options);
    }

    /// <summary>
    /// Проверка совместимости: совпадающие хеши определений принимаются без
    /// проверок; разные определения допустимы только в холодной миграции с
    /// аддитивным изменением.
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Action<GameSnapshot, GameDefinition, MigrationMode, MigrationOptions?>> CompatibilityChecks =
        new Dictionary<bool, Action<GameSnapshot, GameDefinition, MigrationMode, MigrationOptions?>>
        {
            // Хеши определений совпадают: определения совместимы в любом режиме.
            [true] = (_, _, _, _) => { },

            // Определения различаются: холодная миграция с аддитивным изменением.
            [false] = EnsureAdditiveCompatible,
        };

    private static void EnsureAdditiveCompatible(
        GameSnapshot snapshot,
        GameDefinition target,
        MigrationMode mode,
        MigrationOptions? options)
    {
        Require.That(mode != MigrationMode.Hot,
            () => new NotSupportedException(
                "Hot migration requires an identical game definition hash. " +
                "Use cold migration for an additive definition change."));

        Require.That(options is not null && options.AllowAdditiveDefinitionChanges,
            () => new NotSupportedException(
                "Cold migration requires an identical game definition hash. " +
                "A compatible additive change can be enabled explicitly via MigrationOptions.AllowAdditive."));

        GameIdentity.RequireMatch(snapshot.GameId, target.Id,
            () => $"Snapshot game '{snapshot.GameId}' does not match target game '{target.Id}'.");

        var targetTypes = target.ObjectTypes.ToDictionary(
            type => type.Name,
            type => type,
            StringComparer.OrdinalIgnoreCase);

        foreach (var snapshotType in snapshot.Definition.ObjectTypes)
        {
            Require.That(targetTypes.TryGetValue(snapshotType.Name, out var targetType),
                () => new NotSupportedException(
                    $"Cold migration rejected: target definition has no object type '{snapshotType.Name}'."));

            var targetProperties = targetType!.Properties
                .Select(property => property.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            RequireMembers(snapshotType.Properties, targetProperties.Contains,
                property => $"Cold migration rejected: target type '{targetType.Name}' has no property '{property}'.");
        }

        RequireMembers(snapshot.Objects, item => targetTypes.ContainsKey(item.Type),
            item => $"Cold migration rejected: snapshot object '{item.Id}' has unknown type '{item.Type}'.");

        var targetCapabilities = target.Capabilities
            .Select(capability => capability.Key)
            .ToHashSet(StringComparer.Ordinal);

        RequireMembers(snapshot.PendingCommands, command => targetCapabilities.Contains(command.CommandKey),
            command => $"Cold migration rejected: pending command '{command.CommandKey}' " +
                       "is not registered in the target definition.");
    }

    private static void RequireMembers<T>(IEnumerable<T> values, Func<T, bool> exists, Func<T, string> error)
        where T : class
    {
        var missing = values.FirstOrDefault(value => !exists(value));
        Require.That(missing is null, () => new NotSupportedException(error(missing!)));
    }
}
