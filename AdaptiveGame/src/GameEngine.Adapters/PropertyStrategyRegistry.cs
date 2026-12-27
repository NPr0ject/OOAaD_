using System.Reflection;
using GameEngine.Abstractions;

namespace GameEngine.Adapters;

/// <summary>
/// Реестр пользовательских стратегий, загружаемых из assembly-атрибутов.
/// Чтение и запись хранятся раздельно (ISP): read-only стратегия регистрируется
/// только как читающая и не обязана реализовывать
/// <see cref="IWritePropertyStrategy"/>.
/// </summary>
public sealed class PropertyStrategyRegistry
{
    private readonly Dictionary<PropertyKey, IReadPropertyStrategy> _readers = new();
    private readonly Dictionary<PropertyKey, IWritePropertyStrategy> _writers = new();

    public int Count => _readers.Count;

    /// <summary>
    /// Регистрирует стратегию чтения; если она умеет писать, она становится и
    /// write-стратегией того же ключа. Полная <see cref="IPropertyStrategy"/>
    /// регистрируется этим же методом.
    /// </summary>
    public void Register(PropertyKey key, IReadPropertyStrategy strategy)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        _readers[key] = strategy;

        // Умеет писать — становится write-стратегией того же ключа; иначе
        // запись для ключа снимается: read-only стратегия не может остаться
        // писателем после перерегистрации.
        var writer = strategy as IWritePropertyStrategy;
        _ = writer is not null && Flow.Once(() => _writers[key] = writer);
        _ = writer is not null || _writers.Remove(key);
    }

    public bool TryResolveReader(PropertyKey key, out IReadPropertyStrategy strategy) =>
        _readers.TryGetValue(key, out strategy!);

    public bool TryResolveWriter(PropertyKey key, out IWritePropertyStrategy strategy) =>
        _writers.TryGetValue(key, out strategy!);

    public void RegisterFromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        foreach (var attribute in assembly
                     .GetCustomAttributes(typeof(PropertyStrategyAttribute), inherit: false)
                     .Cast<PropertyStrategyAttribute>())
        {
            var instance = Activator.CreateInstance(attribute.StrategyType)
                ?? throw new InvalidOperationException(
                    $"Cannot create property strategy '{attribute.StrategyType.FullName}'.");

            Register(
                PropertyKey.For(attribute.ContractType, attribute.PropertyName),
                (IReadPropertyStrategy)instance);
        }
    }

    public void RegisterFromAssemblies(params Assembly[] assemblies)
    {
        foreach (var assembly in assemblies)
        {
            RegisterFromAssembly(assembly);
        }
    }
}
