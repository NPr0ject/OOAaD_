using System.Reflection;
using GameEngine.ArchTests.Architecture;

namespace GameEngine.ArchTests;

/// <summary>
/// Структурные инварианты SRP/ISP из docs/solid-review.md и TZ §8.3:
/// узкие интерфейсы ядра и однокомандный контракт ICommand.
/// </summary>
public sealed class SolidStructureTests
{
    /// <summary>Порог ISP для публичных интерфейсов ядра.</summary>
    private const int MaxInterfaceMembers = 8;

    /// <summary>Порог для IScope — контейнера регистраций с parent lookup.</summary>
    private const int MaxScopeMembers = 10;

    /// <summary>
    /// Ядро ISP: узкие порты состояния мира (проверяются отдельно как
    /// потребительские контракты). Агрегат <see cref="AggregateWorld"/> —
    /// не узкий контракт, а сумма этих портов.
    /// </summary>
    private static readonly string[] NarrowWorldPorts =
    {
        "GameEngine.Abstractions.IGameState",
        "GameEngine.Abstractions.IGameObjectStore",
        "GameEngine.Abstractions.IDestroyedObjectSet",
        "GameEngine.Abstractions.IMatchmakingState",
        "GameEngine.Abstractions.IRandomState"
    };

    /// <summary>
    /// <see cref="GameEngine.Abstractions.IGameWorld"/> — агрегат без собственных
    /// объявленных членов, который обязан наследовать ровно документированный
    /// набор узких портов (docs/solid-review.md §4.10).
    /// </summary>
    private const string AggregateWorld = "GameEngine.Abstractions.IGameWorld";

    private static readonly Assembly Abstractions =
        typeof(GameEngine.Abstractions.IScope).Assembly;

    [Fact]
    public void Abstractions_interfaces_have_at_most_8_members()
    {
        // Агрегат IGameWorld — не узкий контракт, а сумма портов: его проверяет
        // GameWorld_is_an_aggregate_over_declared_narrow_ports (0 своих членов и
        // ровно документированный набор базовых интерфейсов).
        var offenders = PublicInterfaces()
            .Where(type => !string.Equals(
                EngineTypeGraph.DisplayName(type),
                AggregateWorld,
                StringComparison.Ordinal))
            .Where(type => !NarrowWorldPorts.Contains(
                EngineTypeGraph.DisplayName(type),
                StringComparer.Ordinal))
            .Select(type => new { Type = type, Members = MemberNames(type) })
            .Where(item => item.Members.Count > MaxInterfaceMembers)
            .Select(item =>
                $"{EngineTypeGraph.DisplayName(item.Type)}: {item.Members.Count} членов (> {MaxInterfaceMembers}) — " +
                string.Join(", ", item.Members))
            .OrderBy(description => description, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            $"ISP: интерфейсы ядра должны быть узкими (≤ {MaxInterfaceMembers} членов, " +
            "включая унаследованные). Найдены широкие контракты:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    /// <summary>
    /// ISP для узких портов мира: у каждого из них не больше 8 членов вместе с
    /// унаследованными, иначе порт перестал быть узким для потребителя.
    /// </summary>
    [Fact]
    public void Narrow_world_ports_have_at_most_8_members_including_inherited()
    {
        var offenders = NarrowWorldPorts
            .Select(name => ResolveInterface(name))
            .Select(type => new { Type = type, Members = MemberNames(type) })
            .Where(item => item.Members.Count > MaxInterfaceMembers)
            .Select(item =>
                $"{EngineTypeGraph.DisplayName(item.Type)}: {item.Members.Count} членов (> {MaxInterfaceMembers}) — " +
                string.Join(", ", item.Members))
            .OrderBy(description => description, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "ISP: узкие порты состояния мира не должны превышать " +
            $"{MaxInterfaceMembers} членов (считая унаследованные):" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));

        // Самопроверка: счётчик обязан видеть унаследованные члены и падать на
        // синтетическом интерфейсе из 9 членов (2 своих + 7 унаследованных).
        var synthetic = typeof(SolidStructureTests).Assembly.GetType(
            "GameEngine.ArchTests.SolidStructureTests+ISyntheticWideInterface",
            throwOnError: true)!;
        var wide = CountMembers(synthetic);
        Assert.True(
            wide > MaxInterfaceMembers,
            $"Самопроверка ISP выродилась: у синтетического интерфейса из 9 членов " +
            $"насчитано {wide} (ожидалось > {MaxInterfaceMembers}).");
    }

    /// <summary>
    /// <see cref="GameEngine.Abstractions.IGameWorld"/> — агрегат: собственных
    /// объявленных членов нет, а наследует он ровно документированный набор
    /// узких портов. Любое расширение агрегата — регрессия ISP.
    /// </summary>
    [Fact]
    public void GameWorld_is_an_aggregate_over_declared_narrow_ports()
    {
        var world = ResolveInterface(AggregateWorld);

        var declared = DeclaredMemberNames(world);
        Assert.True(
            declared.Count == 0,
            $"ISP: '{AggregateWorld}' должен быть агрегатом без собственных членов, " +
            $"а объявляет {declared.Count}: {string.Join(", ", declared)}. " +
            "Новый член добавляйте в узкий порт, а не в агрегат.");

        var inherited = world.GetInterfaces()
            .Select(EngineTypeGraph.DisplayName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var expected = NarrowWorldPorts
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            inherited.SequenceEqual(expected, StringComparer.Ordinal),
            $"ISP: '{AggregateWorld}' должен наследовать ровно {expected.Length} узких портов " +
            $"({string.Join(", ", expected)}), а наследует {inherited.Length} " +
            $"({string.Join(", ", inherited)}).");
    }

    [Fact]
    public void Scope_interface_has_at_most_10_members()
    {
        var scope = PublicInterfaces()
            .FirstOrDefault(type => type.Name == "IScope");

        Assert.True(
            scope is not null,
            "Публичный интерфейс IScope не найден в ядре — обновить архитектурный тест " +
            "(TZ §8.3 требует контракт scope с Id/Parent/IsRoot/RegistrationKeys/Resolve/Register).");

        var members = MemberNames(scope!);
        var membersText = string.Join(", ", members);
        Assert.True(
            members.Count <= MaxScopeMembers,
            $"SRP: '{EngineTypeGraph.DisplayName(scope!)}' объявляет {members.Count} членов " +
            $"(> {MaxScopeMembers}): {membersText}. " +
            "Scope — контейнер регистраций, его контракт должен оставаться узким.");
    }

    [Fact]
    public void Command_interface_declares_exactly_one_execute_method()
    {
        var command = PublicInterfaces()
            .FirstOrDefault(type => type.Name == "ICommand");

        Assert.True(
            command is not null,
            "Публичный интерфейс ICommand не найден в ядре — обновить архитектурный тест.");

        var methods = command!
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName)
            .ToArray();

        var methodNames = string.Join(", ", methods.Select(method => method.Name));
        Assert.True(
            methods.Length == 1,
            $"ICommand должен объявлять ровно один метод, найдено {methods.Length}: " +
            $"{methodNames}.");

        Assert.Equal("Execute", methods[0].Name);
        Assert.Equal(typeof(void), methods[0].ReturnType);
        Assert.Empty(methods[0].GetParameters());
    }

    private static IReadOnlyList<Type> PublicInterfaces() =>
        Abstractions
            .GetTypes()
            .Where(type => type.IsInterface && type.IsPublic)
            .OrderBy(type => EngineTypeGraph.DisplayName(type), StringComparer.Ordinal)
            .ToArray();

    private static Type ResolveInterface(string typeName)
    {
        var type = PublicInterfaces()
            .FirstOrDefault(candidate =>
                string.Equals(EngineTypeGraph.DisplayName(candidate), typeName, StringComparison.Ordinal));

        Assert.True(
            type is not null,
            $"Публичный интерфейс '{typeName}' не найден в ядре — обновить архитектурный тест ISP.");

        return type!;
    }

    /// <summary>
    /// Члены интерфейса без аксессоров свойств (get_/set_/add_/remove_),
    /// иначе свойства считались бы дважды. Учитываются и унаследованные члены:
    /// <see cref="Type.GetMembers()"/> для интерфейса возвращает только
    /// объявленные (проверено на .NET 8: у IB : IA видны лишь члены IB),
    /// поэтому базовые интерфейсы обходятся явно — порог ISP нельзя обойти
    /// разбиением на части с наследованием.
    /// </summary>
    private static IReadOnlyList<string> MemberNames(Type type) =>
        type.GetInterfaces()
            .Append(type)
            .SelectMany(candidate => DeclaredMemberNames(candidate))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    /// <summary>Только объявленные члены: агрегат не должен добавлять своих.</summary>
    private static IReadOnlyList<string> DeclaredMemberNames(Type type) =>
        type
            .GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(IsCountedMember)
            .Select(member => member.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    private static bool IsCountedMember(MemberInfo member)
    {
        // Аксессоры свойств и событий — тоже MethodInfo, поэтому MemberType
        // здесь не фильтр: иначе get_X считался бы отдельным членом.
        return member switch
        {
            MethodBase method => !method.IsSpecialName,
            PropertyInfo property => !property.IsSpecialName,
            EventInfo @event => !@event.IsSpecialName,
            _ => false
        };
    }

    private static int CountMembers(Type type) => MemberNames(type).Count;

    /// <summary>Синтетический широкий контракт для самопроверки счётчика ISP.</summary>
    public interface ISyntheticWideInterface :
        ISyntheticWideInterfacePartA,
        ISyntheticWideInterfacePartB
    {
        int OwnA { get; }

        int OwnB { get; }
    }

    public interface ISyntheticWideInterfacePartA
    {
        int A1 { get; }

        int A2 { get; }

        int A3 { get; }
    }

    public interface ISyntheticWideInterfacePartB
    {
        int B1 { get; }

        int B2 { get; }

        int B3 { get; }

        int B4 { get; }
    }
}
