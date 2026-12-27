using System.Reflection;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.IoC;

namespace GameEngine.Hosting;

/// <summary>
/// Кодогенерация и рефлексия для формирования стратегий разрешения зависимостей:
/// автоматическая регистрация команд и адаптеров по сканированию сборки.
/// Находятся все классы-наследники <see cref="ICommand"/>, у которых имя
/// оканчивается на «Command», ровно один публичный конструктор имеет ровно один
/// параметр и тип параметра — интерфейс. Для каждой такой команды регистрируются
/// две зависимости: адаптер контракта (ключ — полное имя интерфейса с заменой
/// точек на '_' и суффиксом «Adapter») и сама команда (ключ — «Commands_» +
/// полное имя класса с заменой точек на '_'); фабрика команды разрешает адаптер
/// через IoC по имени адаптера с теми же аргументами.
/// </summary>
public static class CommandRegistration
{
    /// <summary>Общая фабрика адаптеров: один набор property-стратегий на вызов.</summary>
    private static readonly DispatchProxyAdapterFactory AdapterFactory =
        AdapterFactoryBuilder.Create(typeof(CommandRegistration).Assembly);

    /// <summary>Сборки, уже обработанные <see cref="RegisterFrom"/>: повторный вызов пропускается.</summary>
    private static readonly HashSet<Assembly> ProcessedAssemblies = new();

    private static readonly object RegistrationLock = new();

    /// <summary>
    /// Регистрирует команды и адаптеры из одной сборки. Повторный вызов для той
    /// же сборки безопасен: регистрации не повторяются, исключений нет.
    /// </summary>
    /// <returns>Ключи команд, зарегистрированные этим вызовом (при повторе — пустой список).</returns>
    public static IReadOnlyList<string> RegisterFrom(Assembly assembly) =>
        RegisterFrom(new[] { assembly });

    /// <summary>Регистрация сразу из нескольких сборок; см. <see cref="RegisterFrom(Assembly)"/>.</summary>
    public static IReadOnlyList<string> RegisterFrom(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);

        return assemblies
            .Where(TryMarkProcessed)
            .SelectMany(RegisterAssembly)
            .ToArray();
    }

    /// <summary>Помечает сборку обработанной; false означает «уже была обработана раньше».</summary>
    private static bool TryMarkProcessed(Assembly assembly)
    {
        lock (RegistrationLock)
        {
            return ProcessedAssemblies.Add(assembly);
        }
    }

    private static IEnumerable<string> RegisterAssembly(Assembly assembly)
    {
        foreach (var candidate in assembly.GetTypes()
                     .Where(type => type is { IsClass: true, IsAbstract: false })
                     .Where(type => typeof(ICommand).IsAssignableFrom(type))
                     .Where(type => type.Name.EndsWith("Command", StringComparison.Ordinal))
                     .Select(type => type.GetConstructors()
                         .Where(ctor => ctor.GetParameters().Length == 1)
                         .ToArray())
                     .Where(ctors => ctors.Length == 1)
                     .Select(ctors => (Ctor: ctors[0], Parameter: ctors[0].GetParameters()[0]))
                     .Where(candidate => candidate.Parameter.ParameterType.IsInterface))
        {
            yield return RegisterCommand(candidate.Ctor, candidate.Parameter.ParameterType);
        }
    }

    /// <summary>Регистрирует пару «адаптер контракта + команда» и возвращает ключ команды.</summary>
    private static string RegisterCommand(ConstructorInfo constructor, Type contractType)
    {
        var adapterKey = AdapterKey(contractType);
        var commandKey = CommandKey(constructor.DeclaringType!);
        var createMethod = typeof(DispatchProxyAdapterFactory)
            .GetMethod(nameof(DispatchProxyAdapterFactory.Create), BindingFlags.Public | BindingFlags.Instance)!
            .MakeGenericMethod(contractType);

        // Адаптер: прокси контракта вокруг IGameItem, переданного первым аргументом.
        GameIoC.Register(
            adapterKey,
            args => createMethod.Invoke(AdapterFactory, new[] { args[0] })!);

        // Команда: адаптер разрешается через IoC по имени адаптера с теми же args.
        GameIoC.Register(
            commandKey,
            args => constructor.Invoke(new[] { GameIoC.Resolve(adapterKey, args) })!);

        return commandKey;
    }

    /// <summary>Ключ адаптера: полное имя интерфейса без точек и суффикс «Adapter».</summary>
    private static string AdapterKey(Type contractType) =>
        contractType.FullName!.Replace('.', '_') + "Adapter";

    /// <summary>Ключ команды: «Commands_» + полное имя класса без точек.</summary>
    private static string CommandKey(Type commandType) =>
        "Commands_" + commandType.FullName!.Replace('.', '_');
}
