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

        if (string.Equals(snapshot.GameDefinitionHash, target.Hash, StringComparison.Ordinal))
        {
            return;
        }

        if (mode == MigrationMode.Hot)
        {
            throw new NotSupportedException(
                "Hot migration requires an identical game definition hash. " +
                "Use cold migration for an additive definition change.");
        }

        if (options is null || !options.AllowAdditiveDefinitionChanges)
        {
            throw new NotSupportedException(
                "Cold migration requires an identical game definition hash. " +
                "A compatible additive change can be enabled explicitly via MigrationOptions.AllowAdditive.");
        }

        if (!string.Equals(snapshot.GameId, target.Id, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Snapshot game '{snapshot.GameId}' does not match target game '{target.Id}'.");
        }

        var targetTypes = target.ObjectTypes.ToDictionary(
            type => type.Name,
            type => type,
            StringComparer.OrdinalIgnoreCase);

        foreach (var snapshotType in snapshot.Definition.ObjectTypes)
        {
            if (!targetTypes.TryGetValue(snapshotType.Name, out var targetType))
            {
                throw new NotSupportedException(
                    $"Cold migration rejected: target definition has no object type '{snapshotType.Name}'.");
            }

            var targetProperties = targetType.Properties
                .Select(property => property.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var property in snapshotType.Properties)
            {
                if (!targetProperties.Contains(property))
                {
                    throw new NotSupportedException(
                        $"Cold migration rejected: target type '{targetType.Name}' " +
                        $"has no property '{property}'.");
                }
            }
        }

        foreach (var item in snapshot.Objects)
        {
            if (!targetTypes.ContainsKey(item.Type))
            {
                throw new NotSupportedException(
                    $"Cold migration rejected: snapshot object '{item.Id}' " +
                    $"has unknown type '{item.Type}'.");
            }
        }

        var targetCapabilities = target.Capabilities
            .Select(capability => capability.Key)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var command in snapshot.PendingCommands)
        {
            if (!targetCapabilities.Contains(command.CommandKey))
            {
                throw new NotSupportedException(
                    $"Cold migration rejected: pending command '{command.CommandKey}' " +
                    "is not registered in the target definition.");
            }
        }
    }
}
