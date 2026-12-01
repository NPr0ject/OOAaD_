namespace GameEngine.ArchTests.Architecture;

/// <summary>
/// Временный .cs-файл вне репозитория. Нужен для самопроверки сканеров: тесты
/// архитектуры обязаны падать, когда нарушение действительно есть, поэтому
/// детекторы проверяются на синтетическом коде.
/// </summary>
internal sealed class TemporarySource : IDisposable
{
    private TemporarySource(string fullPath) => FullPath = fullPath;

    internal string FullPath { get; }

    internal static TemporarySource Create(params string[] lines)
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "gameengine-archtest-" + Guid.NewGuid().ToString("N") + ".cs");

        File.WriteAllLines(path, lines);
        return new TemporarySource(path);
    }

    internal SourceFile AsSourceFile() => new("Synthetic", FullPath);

    public void Dispose() => File.Delete(FullPath);
}
