using System.Reflection;
using GameEngine.Abstractions;

namespace GameEngine.Adapters;

/// <summary>Фабрика адаптеров на DispatchProxy.</summary>
public sealed class DispatchProxyAdapterFactory : IAdapterFactory
{
    private readonly Dictionary<(string Contract, string Method), IAdapterMethodHandler> _methodHandlers =
        new();

    private readonly AdapterPropertyDispatcher _properties;
    private readonly AdapterMethodDispatcher _methods;

    /// <summary>
    /// Зависимости для чтения и записи принимаются одним агрегатом
    /// <see cref="IGameItemPropertyAccessor"/>, но диспетчер свойств получает их
    /// как узкие порты <see cref="IGameItemPropertyReader"/> и
    /// <see cref="IGameItemPropertyWriter"/> (ISP).
    /// </summary>
    public DispatchProxyAdapterFactory(IGameItemPropertyAccessor accessor)
    {
        ArgumentNullException.ThrowIfNull(accessor);

        _properties = new AdapterPropertyDispatcher(accessor, accessor);
        _methods = new AdapterMethodDispatcher(this);
    }

    public void RegisterMethodHandler(
        Type contractType,
        string methodName,
        IAdapterMethodHandler handler)
    {
        ArgumentNullException.ThrowIfNull(contractType);
        ArgumentException.ThrowIfNullOrWhiteSpace(methodName);
        ArgumentNullException.ThrowIfNull(handler);

        Require.That(contractType.IsInterface, () => new ArgumentException(
            $"Contract must be an interface, got '{contractType.FullName}'.",
            nameof(contractType)));

        _methodHandlers[(contractType.FullName!, methodName)] = handler;
    }

    public T Create<T>(IGameItem item) where T : class
    {
        ArgumentNullException.ThrowIfNull(item);

        Require.That(typeof(T).IsInterface, () => new NotSupportedException(
            $"Adapter contract must be an interface, got '{typeof(T).FullName}'."));

        var proxy = DispatchProxy.Create<T, GameItemAdapterProxy>();
        ((GameItemAdapterProxy)(object)proxy).Initialize(
            item,
            typeof(T),
            _properties,
            _methods);
        return proxy;
    }

    internal bool TryGetMethodHandler(
        Type contractType,
        string methodName,
        out IAdapterMethodHandler handler)
    {
        // Обработчик ищется по контракту и его базовым интерфейсам: побеждает
        // первый зарегистрированный в этой цепочке.
        IReadOnlyDictionary<(string Contract, string Method), IAdapterMethodHandler> handlers =
            _methodHandlers;
        var resolved = EnumerateContracts(contractType)
            .Select(contract => handlers.GetValueOrDefault((contract.FullName!, methodName)))
            .FirstOrDefault(found => found is not null);
        handler = resolved!;
        return resolved is not null;
    }
    private static IEnumerable<Type> EnumerateContracts(Type contract)
    {
        yield return contract;
        foreach (var inherited in contract.GetInterfaces())
        {
            yield return inherited;
        }
    }
}
