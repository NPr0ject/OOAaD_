using GameEngine.ArchTests.Architecture;

namespace GameEngine.ArchTests;

/// <summary>
/// NFR-01 (SOLID: ядро не зависит от конкретной игры) и NFR-03 (DIP: зависимости
/// через интерфейсы, DI в composition root). Проверяется по .csproj, а не по
/// отдельным классам.
/// </summary>
public sealed class DependencyDirectionTests
{
    private static readonly IReadOnlyDictionary<string, ProjectFile> Projects =
        ProjectFile.ReadAll().ToDictionary(project => project.Name, StringComparer.Ordinal);

    private static readonly string[] EngineProjects =
        Projects.Keys
            .Where(name => name.StartsWith("GameEngine.", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public void Abstractions_depends_on_no_other_engine_project()
    {
        var forbidden = EngineProjects
            .Where(name => name != "GameEngine.Abstractions")
            .ToArray();

        AssertNoProjectReference("GameEngine.Abstractions", forbidden);
    }

    [Fact]
    public void Runtime_does_not_depend_on_Dsl()
    {
        // Связка Runtime + Dsl разрешена только проекту интеграции
        // (GameEngine.Hosting / GameEngine.Dsl.Hosting — docs/solid-review.md §4.3).
        // Сам GameEngine.Runtime о конкретном языке знать не должен.
        AssertNoProjectReference("GameEngine.Runtime", "GameEngine.Dsl");
    }

    [Fact]
    public void Commands_depends_only_on_abstractions()
    {
        AssertNoProjectReference(
            "GameEngine.Commands",
            "GameEngine.IoC",
            "GameEngine.Adapters",
            "GameEngine.Dsl",
            "GameEngine.Runtime");
    }

    [Fact]
    public void Dsl_does_not_depend_on_runtime_or_serialization()
    {
        AssertNoProjectReference(
            "GameEngine.Dsl",
            "GameEngine.Runtime",
            "GameEngine.Serialization");
    }

    [Fact]
    public void Serialization_does_not_depend_on_infrastructure_projects()
    {
        AssertNoProjectReference(
            "GameEngine.Serialization",
            "GameEngine.Adapters",
            "GameEngine.Dsl",
            "GameEngine.IoC");
    }

    [Fact]
    public void Engine_projects_do_not_reference_external_nuget_packages()
    {
        // GameEngine.Analyzers сюда не входит: это инструмент сборки
        // (Microsoft.CodeAnalysis), а не часть ядра движка. Ядро же живёт только
        // на BCL и lib-сборках преподавателя.
        var offenders = ArchPaths.CoreProjects
            .Select(GetProject)
            .Where(project => project.PackageReferences.Count > 0)
            .Select(project =>
                project.RelativePath + ": " + string.Join(", ", project.PackageReferences))
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "Ядро должно зависеть только от BCL и lib-сборок преподавателя (TZ §8.1); " +
            "найдены NuGet-пакеты:" + Environment.NewLine +
            string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Core_does_not_depend_on_policy_libraries_or_apps()
    {
        // NFR-01/NFR-02: игровые правила живут в policy-библиотеках
        // (GameEngine.Policies.*), приложения и хосты — в Demo/Http, сборка
        // Runtime+Dsl — в GameEngine.Hosting. Ядро не должно знать ни про один
        // из этих проектов; зависимости идут только «сверху вниз».
        var forbidden = Projects.Keys
            .Where(name =>
                name.StartsWith("GameEngine.Policies", StringComparison.Ordinal)
                || name is "GameEngine.Demo" or "GameEngine.Http" or "GameEngine.Server"
                    or "GameEngine.Hosting" or "GameEngine.Analyzers")
            .ToArray();

        var offenders = ArchPaths.CoreProjects
            .Select(GetProject)
            .SelectMany(project => project.ProjectReferences
                .Where(reference => forbidden.Contains(reference, StringComparer.Ordinal))
                .Select(reference =>
                    $"{project.RelativePath}: {project.Name} -> {reference}"))
            .OrderBy(description => description, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "Ядро не должно ссылаться на policy-библиотеки, приложения или проект " +
            "интеграции:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Integration_project_glues_Runtime_and_Dsl_only()
    {
        // Интеграционному проекту разрешено соединять Runtime и Dsl — это его
        // единственная ответственность (docs/solid-review.md §4.3). Если проект
        // ещё не создан, проверка не применяется.
        var integration = Projects.Values
            .FirstOrDefault(project => project.Name is "GameEngine.Hosting" or "GameEngine.Dsl.Hosting");

        if (integration is null)
        {
            return;
        }

        AssertNoProjectReference(integration.Name, "GameEngine.Demo", "GameEngine.Http", "GameEngine.Analyzers");

        var hasRuntime = integration.ProjectReferences.Contains("GameEngine.Runtime", StringComparer.Ordinal);
        var hasDsl = integration.ProjectReferences.Contains("GameEngine.Dsl", StringComparer.Ordinal);

        Assert.True(
            hasRuntime && hasDsl,
            $"{integration.Name} должен связывать GameEngine.Runtime и GameEngine.Dsl " +
            $"(TZ §8.1, docs/solid-review.md §4.3), а ссылается на: " +
            $"{string.Join(", ", integration.ProjectReferences)}.");
    }

    [Fact]
    public void Every_engine_project_is_classified_for_architecture_rules()
    {
        // Архитектурные правила привязаны к ролям: ядро (CoreProjects),
        // policy-библиотеки игр, проект интеграции, приложения/хосты и инструмент
        // сборки. Новый проект обязан быть отнесён к роли, иначе он молча
        // выпадет из NFR-04/NFR-08-проверок.
        var unclassified = Projects.Keys
            .Where(name => name.StartsWith("GameEngine.", StringComparison.Ordinal))
            .Where(name =>
                !ArchPaths.CoreProjects.Contains(name, StringComparer.Ordinal)
                && !name.StartsWith("GameEngine.Policies", StringComparison.Ordinal)
                && name is not ("GameEngine.Hosting" or "GameEngine.Dsl.Hosting"
                    or "GameEngine.Demo" or "GameEngine.Http" or "GameEngine.Server"
                    or "GameEngine.Analyzers"))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            unclassified.Length == 0,
            "Новые проекты движка не отнесены к роли (ядро / policy / интеграция / " +
            "приложение / инструмент) — обновить архитектурные правила:" +
            Environment.NewLine + string.Join(", ", unclassified));
    }

    [Fact]
    public void Solid_analyzer_is_referenced_as_a_build_time_analyzer_only()
    {
        // Правила GE0001..GE0004 подключаются как анализатор компилятора:
        // OutputItemType="Analyzer" + ReferenceOutputAssembly="false"
        // (src/Directory.Build.props). Такая ссылка не попадает в выходную
        // сборку, поэтому её наличие у ядра не нарушает NFR-01/NFR-03.
        // Проверка применима только когда проект анализатора уже существует:
        // на ранних этапах истории движка его ещё нет.
        if (!Projects.ContainsKey("GameEngine.Analyzers"))
        {
            return;
        }

        var coreWithAnalyzer = ArchPaths.CoreProjects
            .Select(GetProject)
            .Where(project => project.AnalyzerReferences.Contains("GameEngine.Analyzers", StringComparer.Ordinal))
            .Select(project => project.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            coreWithAnalyzer.Length == ArchPaths.CoreProjects.Count,
            "Каждый проект ядра должен подключать SOLID-анализатор как анализатор " +
            "компилятора (src/Directory.Build.props). Подключён у: " +
            string.Join(", ", coreWithAnalyzer));

        var asRuntimeDependency = Projects.Values
            .Where(project => project.ProjectReferences.Contains("GameEngine.Analyzers", StringComparer.Ordinal))
            .Select(project => project.RelativePath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            asRuntimeDependency.Length == 0,
            "SOLID-анализатор не должен быть runtime-зависимостью " +
            "(нужен ReferenceOutputAssembly=\"false\"):" + Environment.NewLine +
            string.Join(Environment.NewLine, asRuntimeDependency));
    }

    private static void AssertNoProjectReference(string projectName, params string[] forbidden)
    {
        var project = GetProject(projectName);
        var violations = project.ProjectReferences
            .Where(reference => forbidden.Contains(reference, StringComparer.Ordinal))
            .OrderBy(reference => reference, StringComparer.Ordinal)
            .ToArray();

        var forbiddenText = string.Join(", ", forbidden);
        Assert.True(
            violations.Length == 0,
            $"NFR-01/NFR-03: '{projectName}' не должен ссылаться на " +
            $"{forbiddenText}; в {project.RelativePath} найдено: " +
            $"{string.Join(", ", violations)}.");
    }

    private static ProjectFile GetProject(string projectName)
    {
        var known = string.Join(", ", EngineProjects);
        Assert.True(
            Projects.ContainsKey(projectName),
            $"Проект '{projectName}' не найден среди src\\*\\*.csproj — обновить архитектурный тест. " +
            $"Найдены: {known}.");

        return Projects[projectName];
    }
}
