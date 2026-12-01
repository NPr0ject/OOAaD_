using GameEngine.ArchTests.Architecture;

namespace GameEngine.ArchTests;

/// <summary>
/// NFR-04 (TZ §6, AGENTS.md): «никаких проверок конкретной игры в ядре».
/// Маркеры взяты из запретов AGENTS.md/TZ: корабли, танки, шахматы, снаряды.
/// Комментарии и строковые литералы исключаются, docs не сканируются.
/// </summary>
public sealed class CorePurityTests
{
    private static readonly string[] GameMarkers =
    {
        "Ship",
        "Starship",
        "Tank",
        "Knight",
        "Meteor",
        "FuelTruck",
        "Projectile",
        "ChessPiece"
    };

    [Fact]
    public void Core_sources_do_not_mention_game_specific_types()
    {
        var offenders = ArchPaths.CoreSourceFiles()
            .SelectMany(file => GameMarkers.SelectMany(marker => SourceScanner
                .IdentifiersContaining(file, marker)
                .Select(hit =>
                    $"{file.RelativePath}:{hit.Line} — идентификатор '{hit.Identifier}' " +
                    $"содержит игровое имя '{marker}'")))
            .OrderBy(description => description, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "NFR-04: в исходниках ядра найдены упоминания конкретной игры " +
            "(ожидалось 0):" + Environment.NewLine +
            string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Core_assemblies_do_not_declare_game_specific_types_or_members()
    {
        var metadataScans = ArchPaths.CoreProjects
            .Select(project => AssemblyMetadataReader.ReadAssembly(
                System.Reflection.Assembly.Load(project)))
            .ToArray();

        var offenders = metadataScans
            .SelectMany(metadata => CorePurityRules.FindGameTypeOffenders(metadata, GameMarkers))
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "NFR-04: в метаданных сборок ядра найдены игровые типы/члены:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Core_sources_do_not_check_game_types_with_is_as_or_typeof()
    {
        var pattern =
            $@"\b(?:is|as|typeof)\s*\(?\s*(?:{string.Join("|", GameMarkers)})\b";

        var offenders = ArchPaths.CoreSourceFiles()
            .SelectMany(file => SourceScanner.RegexHits(file, pattern)
                .Select(hit => $"{file.RelativePath}:{hit.Line} — {hit.Text}"))
            .OrderBy(description => description, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "NFR-04: в ядре найдены проверки конкретной игры (is/as/typeof):" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// Самопроверка: детектор обязан находить нарушение в реальном коде и не
    /// реагировать на упоминания в комментариях и строковых литералах. Без неё
    /// «зелёный» тест выше ничего не доказывал бы.
    /// </summary>
    [Fact]
    public void Game_type_detector_catches_violation_in_synthetic_source()
    {
        using var violating = TemporarySource.Create(
            "public sealed class SpawnShipCommand",
            "{",
            "    public bool CanMove(object item) => item is Tank;",
            "    public Type Contract => typeof(Knight);",
            "}");

        var file = violating.AsSourceFile();

        Assert.NotEmpty(SourceScanner.IdentifiersContaining(file, "Ship"));
        Assert.NotEmpty(SourceScanner.IdentifiersContaining(file, "Tank"));
        Assert.NotEmpty(SourceScanner.RegexHits(
            file,
            @"\b(?:is|as|typeof)\s*\(?\s*(?:Ship|Starship|Tank|Knight|Meteor|FuelTruck|Projectile|ChessPiece)\b"));

        using var clean = TemporarySource.Create(
            "// класс SpawnShipCommand и проверка item is Tank — только комментарий",
            "public sealed class SpawnObjectCommand",
            "{",
            "    public string Message => \"Ship 'x' appeared, item is Tank\";",
            "}");

        var cleanFile = clean.AsSourceFile();

        Assert.Empty(SourceScanner.IdentifiersContaining(cleanFile, "Ship"));
        Assert.Empty(SourceScanner.IdentifiersContaining(cleanFile, "Tank"));
        Assert.Empty(SourceScanner.RegexHits(
            cleanFile,
            @"\b(?:is|as|typeof)\s*\(?\s*(?:Ship|Tank)\b"));
    }

    [Fact]
    public void Assembly_metadata_scan_reads_real_types_and_flags_synthetic_game_type()
    {
        var metadata = AssemblyMetadataReader.ReadAssembly(
            System.Reflection.Assembly.Load("GameEngine.Commands"));

        Assert.True(
            metadata.DefinedTypes.Count >= 5,
            $"Чтение метаданных вернуло всего {metadata.DefinedTypes.Count} типов — проверка NFR-04 выродилась.");
        Assert.Contains(
            metadata.DefinedTypes,
            type => type.FullName == "GameEngine.Commands.MacroCommand");
        Assert.Contains("GameEngine.Abstractions", metadata.AssemblyReferences);

        var synthetic = new AssemblyMetadata(
            "GameEngine.Commands",
            Array.Empty<string>(),
            new[]
            {
                new DefinedType("GameEngine.Commands.SpawnShipCommand", new[] { "Execute" }),
                new DefinedType("GameEngine.Commands.MacroCommand", new[] { "Execute" })
            },
            Array.Empty<ExternalTypeReference>());

        var offenders = CorePurityRules.FindGameTypeOffenders(synthetic, GameMarkers);

        Assert.NotEmpty(offenders);
        Assert.All(offenders, offender => Assert.Contains("SpawnShipCommand", offender, StringComparison.Ordinal));
    }
}
