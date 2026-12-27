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

        return AdapterPropertyDispatcher.IsPropertyAccessor(method, out var propertyName)
            ? _properties.Invoke(
                method,
                propertyName,
                _contractType,
                _item,
                arguments)
            : _methods.Invoke(_item, _contractType, method, arguments);
    }
}
