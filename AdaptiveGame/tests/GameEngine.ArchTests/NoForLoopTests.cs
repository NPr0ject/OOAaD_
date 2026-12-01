using GameEngine.ArchTests.Architecture;

namespace GameEngine.ArchTests;

/// <summary>
/// Требование заказчика: вместо инструкции <c>for</c> использовать LINQ.
/// Проверяются все проекты <c>src\GameEngine.*</c>; комментарии и строковые
/// литералы исключены, поэтому упоминание слова for в тексте ошибки не считается
/// нарушением.
/// </summary>
public sealed class NoForLoopTests
{
    [Fact]
    public void Engine_sources_do_not_use_for_statement()
    {
        var offenders = ArchPaths.AllSourceFiles()
            .SelectMany(file => SourceScanner.RegexHits(file, @"\bfor\s*\(")
                .Select(hit => $"{file.RelativePath}:{hit.Line} — {hit.Text}"))
            .OrderBy(description => description, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "Запрещена инструкция for (требование заказчика: использовать LINQ). " +
            "Найдено:" + Environment.NewLine +
            string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// Страховка от «ложного зелёного»: если сканер перестанет видеть код,
    /// проверка выше станет бессмысленной. Тест убеждается, что сканер видит
    /// ключевые слова и при этом не считает их комментарии и литералы.
    /// </summary>
    [Fact]
    public void Scanner_ignores_comments_and_literals_but_sees_code()
    {
        var sample = string.Join(
            Environment.NewLine,
            "// for (var i = 0; i < 1; i++) — это комментарий",
            "var text = \"for (var i = 0; i < 1; i++)\";",
            "var other = 'f';",
            "foreach (var item in items)",
            "{",
            "    Console.WriteLine(item);",
            "}");

        var stripped = CSharpTextScanner.BlankCommentsAndLiterals(sample);

        Assert.DoesNotContain("for (", stripped, StringComparison.Ordinal);
        Assert.Contains("foreach (", stripped, StringComparison.Ordinal);
        Assert.Equal(
            sample.Split('\n').Length,
            stripped.Split('\n').Length);

        using var violating = TemporarySource.Create(
            "var total = 0;",
            "for (var index = 0; index < items.Count; index++)",
            "{",
            "    total += items[index];",
            "}");

        var hits = SourceScanner.RegexHits(violating.AsSourceFile(), @"\bfor\s*\(");

        Assert.Single(hits);
        Assert.Equal(2, hits[0].Line);

        using var clean = TemporarySource.Create(
            "// for (var index = 0; index < items.Count; index++)",
            "var text = \"for (var index = 0; index < 1; index++)\";",
            "var total = items.Aggregate(0, (sum, item) => sum + item);");

        Assert.Empty(SourceScanner.RegexHits(clean.AsSourceFile(), @"\bfor\s*\("));
    }
}
