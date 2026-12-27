using System.Text.RegularExpressions;
using GameEngine.ArchTests.Architecture;

namespace GameEngine.ArchTests;

/// <summary>
/// TZ §7: «Movement — это имя capability, а не жёстко зашитый класс».
/// Ключи, объявленные в примерах games\*.game, не должны встречаться в коде ядра:
/// ни как идентификаторы, ни как условия if. Комментарии и строковые литералы не
/// считаются (диагностические тексты допустимы) — проверка «мягкая».
/// </summary>
public sealed class StableCapabilityKeysTests
{
    [Fact]
    public void Core_does_not_mention_capability_keys_declared_in_game_files()
    {
        var keys = ReadCapabilityKeys();

        Assert.True(
            keys.Count > 0,
            $"В {ArchPaths.GamesRoot} не найдено ни одного объявления capability \"...\" — " +
            "проверка стала бессмысленной, обновить тест.");

        var offenders = keys
            .SelectMany(key => ArchPaths.CoreSourceFiles()
                .SelectMany(file => SourceScanner.WordHits(file, key)
                    .Select(hit => $"{file.RelativePath}:{hit.Line} — ключ '{key}': {hit.Text}")))
            .OrderBy(description => description, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "Ядро не должно знать имена игровых capability из games\\*.game " +
            "(TZ §7, NFR-01). Найдено в коде ядра:" + Environment.NewLine +
            string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// Самопроверка: ключ capability в коде находится, а в комментарии и строковом
    /// литерале — нет (иначе проверка выше прошла бы «вхолостую»).
    /// </summary>
    [Fact]
    public void Capability_key_detector_sees_code_but_not_comments_or_literals()
    {
        using var violating = TemporarySource.Create(
            "if (capabilityName == Movement)",
            "{",
            "    return default;",
            "}");

        Assert.NotEmpty(SourceScanner.WordHits(violating.AsSourceFile(), "Movement"));

        using var clean = TemporarySource.Create(
            "// раньше здесь было capabilityName == Movement",
            "var message = \"capability Movement is not registered\";",
            "var capabilityName = key;");

        Assert.Empty(SourceScanner.WordHits(clean.AsSourceFile(), "Movement"));
    }

    /// <summary>Ключи из DSL-примеров: строка вида capability "Имя" = команда.</summary>
    internal static IReadOnlyList<string> ReadCapabilityKeys()
    {
        if (!Directory.Exists(ArchPaths.GamesRoot))
        {
            return Array.Empty<string>();
        }

        return Directory
            .EnumerateFiles(ArchPaths.GamesRoot, "*.game", SearchOption.AllDirectories)
            .SelectMany(path => Regex
                .Matches(File.ReadAllText(path), "capability\\s+\"([^\"]+)\"")
                .Select(match => match.Groups[1].Value))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();
    }
}
