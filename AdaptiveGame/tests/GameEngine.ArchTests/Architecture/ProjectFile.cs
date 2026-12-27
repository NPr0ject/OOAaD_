using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace GameEngine.ArchTests.Architecture;

/// <summary>Ссылка на локальную dll (например, контейнер преподавателя).</summary>
internal sealed record DllReference(string Name, string HintPath);

/// <summary>Разобранный .csproj: проектные ссылки, пакеты и локальные dll.</summary>
/// <param name="ProjectReferences">
/// Ссылки времени выполнения. Ссылки на анализаторы сюда не попадают: они
/// помечены <c>OutputItemType="Analyzer"</c>, не входят в выходную сборку и не
/// создают runtime-зависимостей.
/// </param>
/// <param name="AnalyzerReferences">Ссылки времени сборки (Roslyn-анализаторы).</param>
internal sealed record ProjectFile(
    string Name,
    string FullPath,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<string> PackageReferences,
    IReadOnlyList<DllReference> DllReferences,
    IReadOnlyList<string> AnalyzerReferences)
{
    /// <summary>Путь относительно корня решения — для сообщения об ошибке.</summary>
    internal string RelativePath => Path.GetRelativePath(ArchPaths.SolutionRoot, FullPath);

    internal static IReadOnlyList<ProjectFile> ReadAll() =>
        Directory.Exists(ArchPaths.SrcRoot)
            ? Directory
                .EnumerateFiles(ArchPaths.SrcRoot, "*.csproj", SearchOption.AllDirectories)
                .Where(path => !path
                    .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Any(segment => segment is "bin" or "obj"))
                .OrderBy(path => path, StringComparer.Ordinal)
                .Select(Read)
                .ToArray()
            : Array.Empty<ProjectFile>();

    internal static ProjectFile Read(string path)
    {
        var document = XDocument.Load(path);
        var projectName = Path.GetFileNameWithoutExtension(path);

        // MSBuild применяет Directory.Build.props ко всем проектам ниже по
        // каталогу, поэтому тест обязан учитывать те же ссылки, что и компилятор,
        // иначе «зелёная» проверка ничего не доказывает.
        var referenceElements = document
            .Descendants()
            .Where(element => element.Name.LocalName == "ProjectReference")
            .Concat(ReadSharedReferences(path, projectName))
            .ToArray();

        // Ссылка на анализатор — это зависимость времени сборки: помечена
        // OutputItemType="Analyzer" и не попадает в выходную сборку.
        static bool IsAnalyzerReference(XElement element) =>
            string.Equals(
                (string?)element.Attribute("OutputItemType"),
                "Analyzer",
                StringComparison.OrdinalIgnoreCase);

        static string ReferenceName(XElement element) =>
            Path.GetFileNameWithoutExtension(
                ((string?)element.Attribute("Include") ?? string.Empty)
                    .Replace('\\', '/')
                    .Trim());

        var projectReferences = referenceElements
            .Where(element => !IsAnalyzerReference(element))
            .Select(ReferenceName)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var analyzerReferences = referenceElements
            .Where(IsAnalyzerReference)
            .Select(ReferenceName)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var packageReferences = document
            .Descendants()
            .Where(element => element.Name.LocalName == "PackageReference")
            .Select(element => (string?)element.Attribute("Include") ?? (string?)element.Attribute("Update"))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var dllReferences = document
            .Descendants()
            .Where(element => element.Name.LocalName == "Reference")
            .Select(element => new DllReference(
                (string?)element.Attribute("Include") ?? string.Empty,
                (string?)element.Elements().FirstOrDefault(child => child.Name.LocalName == "HintPath") ?? string.Empty))
            .Where(reference => !string.IsNullOrWhiteSpace(reference.Name))
            .ToArray();

        return new ProjectFile(
            projectName,
            path,
            projectReferences,
            packageReferences,
            dllReferences,
            analyzerReferences);
    }

    /// <summary>
    /// Ссылки, приходящие из <c>Directory.Build.props</c> вверх по каталогам
    /// (до корня решения). Условия вида <c>'$(MSBuildProjectName)' != 'X'</c>
    /// учитываются, чтобы не приписать проекту чужую ссылку.
    /// </summary>
    private static IEnumerable<XElement> ReadSharedReferences(string projectPath, string projectName)
    {
        var directories = new List<string>();
        var directory = Path.GetDirectoryName(projectPath);

        while (!string.IsNullOrWhiteSpace(directory) &&
               directory!.StartsWith(ArchPaths.SolutionRoot, StringComparison.OrdinalIgnoreCase))
        {
            directories.Add(directory!);
            if (string.Equals(directory, ArchPaths.SolutionRoot, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            directory = Path.GetDirectoryName(directory);
        }

        return directories
            .Select(candidate => Path.Combine(candidate, "Directory.Build.props"))
            .Where(File.Exists)
            .SelectMany(file => XDocument.Load(file)
                .Descendants()
                .Where(element => element.Name.LocalName == "ProjectReference")
                .Where(element => ConditionAllowsProject(element, projectName)));
    }

    private static bool ConditionAllowsProject(XElement element, string projectName)
    {
        var condition = element
            .AncestorsAndSelf()
            .Select(candidate => (string?)candidate.Attribute("Condition"))
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

        if (string.IsNullOrWhiteSpace(condition))
        {
            return true;
        }

        var notEqual = Regex.Match(condition!, @"\$\(MSBuildProjectName\)'\s*!=\s*'([^']+)'");
        if (notEqual.Success)
        {
            return !string.Equals(projectName, notEqual.Groups[1].Value, StringComparison.OrdinalIgnoreCase);
        }

        var equal = Regex.Match(condition!, @"\$\(MSBuildProjectName\)'\s*==\s*'([^']+)'");
        if (equal.Success)
        {
            return string.Equals(projectName, equal.Groups[1].Value, StringComparison.OrdinalIgnoreCase);
        }

        // Незнакомая форма условия: считаем, что ссылка применяется — так
        // проверка остаётся строгой, а не «зелёной по незнанию».
        return true;
    }

    private static string Normalize(string include) => include.Replace('\\', '/').Trim();
}
