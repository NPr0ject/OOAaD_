namespace GameEngine.ArchTests.Architecture;

/// <summary>
/// NFR-04 в терминах метаданных сборок: в ядре не должно быть типов и членов,
/// названных по конкретной игре.
/// </summary>
internal static class CorePurityRules
{
    internal static IReadOnlyList<string> FindGameTypeOffenders(
        AssemblyMetadata metadata,
        IReadOnlyList<string> markers)
    {
        var byType = metadata.DefinedTypes
            .SelectMany(type => markers
                .Where(marker => type.FullName.Contains(marker, StringComparison.Ordinal))
                .Select(marker =>
                    $"{metadata.AssemblyName} ({metadata.AssemblyName}.dll): тип '{type.FullName}' " +
                    $"содержит игровое имя '{marker}'"));

        var byMember = metadata.DefinedTypes
            .SelectMany(type => type.MemberNames
                .SelectMany(member => markers
                    .Where(marker => member.Contains(marker, StringComparison.Ordinal))
                    .Select(marker =>
                        $"{metadata.AssemblyName} ({metadata.AssemblyName}.dll): член " +
                        $"'{type.FullName}.{member}' содержит игровое имя '{marker}'")));

        return byType
            .Concat(byMember)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(description => description, StringComparer.Ordinal)
            .ToArray();
    }
}
