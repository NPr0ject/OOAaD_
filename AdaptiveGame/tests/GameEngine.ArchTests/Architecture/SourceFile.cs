using System.Text.RegularExpressions;

namespace GameEngine.ArchTests.Architecture;

/// <summary>Один .cs-файл ядра с лениво вычисляемым «кодом без комментариев и строк».</summary>
internal sealed class SourceFile
{
    private readonly Lazy<string> _rawText;
    private readonly Lazy<string> _codeText;
    private readonly Lazy<int[]> _codeLineStarts;

    internal SourceFile(string projectName, string fullPath)
    {
        ProjectName = projectName;
        FullPath = fullPath;
        RelativePath = Path.GetRelativePath(ArchPaths.SolutionRoot, fullPath);
        _rawText = new Lazy<string>(() => File.ReadAllText(fullPath));
        _codeText = new Lazy<string>(() => CSharpTextScanner.BlankCommentsAndLiterals(_rawText.Value));
        _codeLineStarts = new Lazy<int[]>(() => ComputeLineStarts(_codeText.Value));
    }

    internal string ProjectName { get; }

    internal string FullPath { get; }

    /// <summary>Путь относительно корня решения — так его видно в сообщении теста.</summary>
    internal string RelativePath { get; }

    internal string RawText => _rawText.Value;

    /// <summary>Текст, в котором комментарии и строковые литералы заменены пробелами.</summary>
    internal string CodeText => _codeText.Value;

    /// <summary>Номер строки (1-based) по смещению в <see cref="CodeText"/>.</summary>
    internal int LineNumber(int offset)
    {
        var starts = _codeLineStarts.Value;
        var index = Array.BinarySearch(starts, offset);
        return index >= 0 ? index + 1 : ~index;
    }

    private static int[] ComputeLineStarts(string text)
    {
        var starts = new List<int> { 0 };
        var index = 0;
        while (index < text.Length)
        {
            if (text[index] == '\n')
            {
                starts.Add(index + 1);
            }

            index++;
        }

        return starts.ToArray();
    }
}

/// <summary>Найденное в коде совпадение.</summary>
internal sealed record CodeHit(int Line, string Text);

/// <summary>Поиск по «коду» (без комментариев и литералов) с номерами строк.</summary>
internal static class SourceScanner
{
    /// <summary>
    /// Идентификаторы, внутри которых встречается <paramref name="marker"/>.
    /// Нужно для поиска игровых имён в составных идентификаторах:
    /// <c>SpawnShipCommand</c> содержит <c>Ship</c>.
    /// </summary>
    internal static IReadOnlyList<(int Line, string Identifier)> IdentifiersContaining(
        SourceFile file,
        string marker)
    {
        var code = file.CodeText;
        return Regex
            .Matches(code, @"[A-Za-z_][A-Za-z0-9_]*")
            .Where(match => match.Value.Contains(marker, StringComparison.Ordinal))
            .Select(match => (file.LineNumber(match.Index), match.Value))
            .ToArray();
    }

    /// <summary>Совпадения регулярного выражения по «коду» с номерами строк.</summary>
    internal static IReadOnlyList<CodeHit> RegexHits(SourceFile file, string pattern)
    {
        var code = file.CodeText;
        return Regex
            .Matches(code, pattern)
            .Select(match => new CodeHit(file.LineNumber(match.Index), LineText(code, match.Index)))
            .ToArray();
    }

    /// <summary>Целые слова (с границами) по «коду» с номерами строк.</summary>
    internal static IReadOnlyList<CodeHit> WordHits(SourceFile file, string word) =>
        RegexHits(file, $@"\b{Regex.Escape(word)}\b");

    private static string LineText(string code, int offset)
    {
        if (code.Length == 0)
        {
            return string.Empty;
        }

        var start = code.LastIndexOf('\n', Math.Max(0, Math.Min(offset, code.Length - 1)));
        var end = code.IndexOf('\n', offset);
        start = start < 0 ? 0 : start + 1;
        end = end < 0 ? code.Length : end;
        return code[start..end].Trim();
    }
}
