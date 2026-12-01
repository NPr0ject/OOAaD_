using GameEngine.ArchTests.Architecture;

namespace GameEngine.ArchTests;

/// <summary>
/// AGENTS.md и TZ §1/§8.1: свой IoC-контейнер не реализуется. Движок использует
/// контейнер преподавателя (core.dll, scopes.dll) через фасад GameEngine.IoC.
/// Проверяется наличие dll, ссылки в csproj и реальное использование типов
/// контейнера по метаданным сборки GameEngine.IoC.
/// </summary>
public sealed class IoContainerTests
{
    private const string IocProject = "GameEngine.IoC";

    [Fact]
    public void IoC_project_references_teacher_container_dlls()
    {
        var expected = new[] { "core", "scopes" };

        foreach (var dll in expected)
        {
            var path = Path.Combine(ArchPaths.LibRoot, dll + ".dll");
            Assert.True(
                File.Exists(path),
                $"Не найдена сборка контейнера преподавателя: '{path}'. " +
                "Свой IoC-контейнер вместо контейнера преподавателя не реализуется (AGENTS.md).");
        }

        var project = ProjectFile.ReadAll()
            .SingleOrDefault(item => item.Name == IocProject);

        Assert.True(project is not null, $"Проект {IocProject} не найден в src.");

        foreach (var dll in expected)
        {
            var reference = project!.DllReferences.FirstOrDefault(item =>
                string.Equals(item.Name, dll, StringComparison.OrdinalIgnoreCase));

            Assert.True(
                reference is not null,
                $"{project.RelativePath}: нет <Reference Include=\"{dll}\"> на dll контейнера преподавателя.");

            Assert.True(
                reference!.HintPath.Replace('\\', '/').EndsWith($"lib/{dll}.dll", StringComparison.OrdinalIgnoreCase),
                $"{project.RelativePath}: HintPath для '{dll}' должен указывать на lib\\{dll}.dll, " +
                $"а указан '{reference.HintPath}'.");
        }
    }

    [Fact]
    public void Scope_and_GameIoC_use_teacher_container_types_from_metadata()
    {
        var metadata = AssemblyMetadataReader.Read(ArchPaths.CoreAssemblyPath(IocProject));

        foreach (var dll in new[] { "core", "scopes" })
        {
            Assert.True(
                metadata.AssemblyReferences.Contains(dll, StringComparer.OrdinalIgnoreCase),
                $"Сборка {IocProject} не ссылается на '{dll}' в метаданных, хотя должна использовать " +
                "контейнер преподавателя (TZ §1).");
        }

        var externalTypes = metadata.ExternalTypes
            .Select(reference => reference.FullName)
            .ToArray();

        var appTypes = string.Join(
            ", ",
            externalTypes.Where(name => name.StartsWith("App.", StringComparison.Ordinal)));

        Assert.True(
            externalTypes.Contains("App.Scopes.DependencyResolver", StringComparer.Ordinal),
            $"Тип Scope должен резолвить зависимости через App.Scopes.DependencyResolver из scopes.dll; " +
            $"среди внешних типов {IocProject} его нет. Найдено: {appTypes}.");

        Assert.True(
            externalTypes.Contains("App.Ioc", StringComparer.Ordinal),
            $"Фасад GameIoC должен делегировать в App.Ioc из core.dll; среди внешних типов " +
            $"{IocProject} его нет.");
    }
}
