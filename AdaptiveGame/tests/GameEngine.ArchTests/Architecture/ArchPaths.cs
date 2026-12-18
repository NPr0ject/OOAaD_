using System.Reflection;

namespace GameEngine.ArchTests.Architecture;

/// <summary>
/// Расположение исходников вычисляется от каталога тестовой сборки подъёмом вверх
/// до каталога с GameEngine.sln, поэтому в тестах нет абсолютных путей.
/// </summary>
internal static class ArchPaths
{
    /// <summary>Корень решения AdaptiveGame (каталог с GameEngine.sln).</summary>
    internal static string SolutionRoot { get; } = FindSolutionRoot();

    internal static string SrcRoot { get; } = Path.Combine(SolutionRoot, "src");

    internal static string GamesRoot { get; } = Path.Combine(SolutionRoot, "games");

    internal static string LibRoot { get; } = Path.Combine(SolutionRoot, "lib");

    /// <summary>Проекты ядра движка для NFR-01/NFR-04/NFR-08: без Demo и Http.</summary>
    internal static IReadOnlyList<string> CoreProjects { get; } = new[]
    {
        "GameEngine.Abstractions",
        "GameEngine.Commands",
        "GameEngine.Runtime",
        "GameEngine.Adapters",
        "GameEngine.IoC",
        "GameEngine.Dsl",
        "GameEngine.Serialization"
    };

    /// <summary>Все проекты src (включая Demo/Http) — для запрета for.</summary>
    internal static IReadOnlyList<string> AllSourceProjects { get; } =
        Directory.Exists(SrcRoot)
            ? Directory.EnumerateDirectories(SrcRoot)
                .Select(directory => Path.GetFileName(directory))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray()
            : Array.Empty<string>();

    internal static IReadOnlyList<SourceFile> CoreSourceFiles() => SourceFiles(CoreProjects);

    internal static IReadOnlyList<SourceFile> AllSourceFiles() => SourceFiles(AllSourceProjects);

    internal static IReadOnlyList<SourceFile> SourceFiles(IEnumerable<string> projectNames) =>
        projectNames
            .SelectMany(SourceFilesOfProject)
            .ToArray();

    /// <summary>Путь к сборке проекта ядра (сборка уже загружена тестовым хостом).</summary>
    internal static string CoreAssemblyPath(string projectName) =>
        Assembly.Load(projectName).Location;

    private static IReadOnlyList<SourceFile> SourceFilesOfProject(string projectName)
    {
        var directory = Path.Combine(SrcRoot, projectName);
        if (!Directory.Exists(directory))
        {
            return Array.Empty<SourceFile>();
        }

        return Directory
            .EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsGenerated(path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => new SourceFile(projectName, path))
            .ToArray();
    }

    private static bool IsGenerated(string path)
    {
        var relative = Path.GetRelativePath(SrcRoot, path);
        return relative
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => segment is "bin" or "obj");
    }

    private static string FindSolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "GameEngine.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "Не найден GameEngine.sln при подъёме от каталога '" + AppContext.BaseDirectory +
            "'. Тесты архитектуры должны лежать внутри репозитория AdaptiveGame.");
    }
}
