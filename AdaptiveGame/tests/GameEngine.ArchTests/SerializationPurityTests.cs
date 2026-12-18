using GameEngine.Abstractions;
using GameEngine.ArchTests.Architecture;
using GameEngine.Serialization;

namespace GameEngine.ArchTests;

/// <summary>
/// NFR-08 / FR-14 / AC-10: сериализация не тащит сервисы, делегаты и reflection.
/// Проверяется весь граф типов, достижимых от snapshot-корней, а не только
/// класс GameSnapshot.
/// </summary>
public sealed class SerializationPurityTests
{
    private static readonly Type[] SnapshotRoots =
    {
        typeof(GameSnapshot),
        typeof(GameSnapshotDelta),
        typeof(CommandEnvelope),
        typeof(GameDefinition),
        typeof(GameRandom),
        typeof(PropertyKey)
    };

    private static readonly Type[] EngineServiceInterfaces =
    {
        typeof(IScope),
        typeof(ICommand),
        typeof(ICommandResolver),
        typeof(IAdapterFactory),
        typeof(IGameItemPropertyAccessor),
        typeof(IAdapterMethodHandler),
        typeof(IGameEventSink),
        typeof(IGameRule),
        typeof(IGameWorld)
    };

    [Fact]
    public void Snapshot_graph_does_not_expose_delegates_or_reflection_types()
    {
        var graph = EngineTypeGraph.Reachable(SnapshotRoots);

        Assert.True(
            graph.Count >= 10,
            $"Проверка snapshot-графа выродилась: найдено всего {graph.Count} типов. " +
            "Ожидались GameSnapshot, GameSnapshotDelta и их вложенные описатели.");

        var offenders = graph.Keys
            .SelectMany(type => EngineTypeGraph
                .PublicMemberTypes(type)
                .Select(member => new { member.Path, Reason = EngineTypeGraph.DescribeForbidden(member.Type) })
                .Where(item => item.Reason is not null)
                .Select(item => $"{item.Path}: {item.Reason}"))
            .OrderBy(description => description, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "NFR-08/FR-14: snapshot-типы содержат несериализуемые члены:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void Snapshot_graph_does_not_expose_live_engine_services()
    {
        var graph = EngineTypeGraph.Reachable(SnapshotRoots);

        var offenders = graph.Keys
            .SelectMany(type => EngineTypeGraph
                .PublicMemberTypes(type)
                .SelectMany(member => EngineTypeGraph
                    .Unwrap(member.Type)
                    .Where(inner => EngineServiceInterfaces.Contains(inner))
                    .Select(inner => $"{member.Path}: сервисный интерфейс '{inner.FullName}'"))
                .Distinct(StringComparer.Ordinal))
            .OrderBy(description => description, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "NFR-08: в snapshot попадают живые сервисы (сериализуются только данные " +
            "и command-описатели):" + Environment.NewLine +
            string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// Страховка: тест выше обязан падать при появлении делегата в snapshot.
    /// Проверяется на синтетических типах, чтобы правило не «сломалось» молча.
    /// </summary>
    [Fact]
    public void Forbidden_type_detector_recognizes_delegates_and_services()
    {
        Assert.NotNull(EngineTypeGraph.DescribeForbidden(typeof(Func<int>)));
        Assert.NotNull(EngineTypeGraph.DescribeForbidden(typeof(Action)));
        Assert.NotNull(EngineTypeGraph.DescribeForbidden(typeof(Type)));
        Assert.NotNull(EngineTypeGraph.DescribeForbidden(typeof(System.Reflection.PropertyInfo)));
        Assert.NotNull(EngineTypeGraph.DescribeForbidden(typeof(IServiceProvider)));
        Assert.NotNull(EngineTypeGraph.DescribeForbidden(typeof(IReadOnlyList<Func<int>>)));
        Assert.Null(EngineTypeGraph.DescribeForbidden(typeof(string)));
        Assert.Null(EngineTypeGraph.DescribeForbidden(typeof(IReadOnlyDictionary<string, object?>)));
    }
}
