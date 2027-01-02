using System.Reflection;
using GameEngine.Abstractions;

namespace GameEngine.Adapters;

/// <summary>
/// DispatchProxy-адаптер: реализует интерфейс поверх <see cref="IGameItem"/>.
/// Прокси только маршрутизирует вызов в property- или method-dispatch (SRP,
/// находка №16); поиск <see cref="MethodInfo"/> и работа со стратегиями живут в
/// <see cref="AdapterPropertyDispatcher"/> и <see cref="AdapterMethodDispatcher"/>.
/// </summary>
public class GameItemAdapterProxy : DispatchProxy
{
    private static readonly object?[] EmptyArguments = Array.Empty<object?>();

    private IGameItem _item = null!;
    private Type _contractType = null!;
    private AdapterPropertyDispatcher _properties = null!;
    private AdapterMethodDispatcher _methods = null!;

    internal void Initialize(
        IGameItem item,
        Type contractType,
        AdapterPropertyDispatcher properties,
        AdapterMethodDispatcher methods)
    {
        _item = item;
        _contractType = contractType;
        _properties = properties;
        _methods = methods;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var method = targetMethod ?? throw new ArgumentNullException(nameof(targetMethod));
        var arguments = args ?? EmptyArguments;

        var isProperty = AdapterPropertyDispatcher.IsPropertyAccessor(method, out var propertyName);
        return Invokers[isProperty](this, method, propertyName, arguments);
    }

    private static readonly IReadOnlyDictionary<bool, Func<GameItemAdapterProxy, MethodInfo, string, object?[], object?>> Invokers =
        new Dictionary<bool, Func<GameItemAdapterProxy, MethodInfo, string, object?[], object?>>
        {
            [true] = (proxy, method, propertyName, arguments) =>
                proxy._properties.Invoke(method, propertyName, proxy._contractType, proxy._item, arguments),
            [false] = (proxy, method, _, arguments) =>
                proxy._methods.Invoke(proxy._item, proxy._contractType, method, arguments),
        };
}
