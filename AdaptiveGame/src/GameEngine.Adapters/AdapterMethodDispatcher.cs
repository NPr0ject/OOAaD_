using System.Collections.Concurrent;
using System.Reflection;
using GameEngine.Abstractions;

namespace GameEngine.Adapters;

/// <summary>
/// Method-dispatch адаптера: зарегистрированный обработчик, затем CLR-метод
/// объекта. Найденный <see cref="MethodInfo"/> кэшируется по
/// (тип объекта, метод контракта), поэтому повторный вызов не ищет его заново
/// (находка №16).
/// </summary>
internal sealed class AdapterMethodDispatcher
{
    /// <summary>
    /// Кэш найденных CLR-методов. Ключ включает <see cref="MethodInfo"/>
    /// контракта, поэтому перегрузки и вызовы через базовый интерфейс не
    /// смешиваются. Отрицательный результат не кэшируется: метод может
    /// появиться у другого экземпляра/типа, а ошибка должна быть точной.
    /// </summary>
    private static readonly ConcurrentDictionary<(Type ItemType, MethodInfo ContractMethod), MethodInfo>
        MethodCache = new();

    private readonly DispatchProxyAdapterFactory? _factory;

    public AdapterMethodDispatcher(DispatchProxyAdapterFactory? factory)
    {
        _factory = factory;
    }

    public object? Invoke(
        IGameItem item,
        Type contractType,
        MethodInfo method,
        object?[] args)
    {
        if (_factory is not null &&
            _factory.TryGetMethodHandler(contractType, method.Name, out var handler))
        {
            return handler.Invoke(item, method, args);
        }

        var itemMethod = Resolve(item.GetType(), method);
        if (itemMethod is null)
        {
            throw new NotSupportedException(
                $"Adapter method '{contractType.FullName}.{method.Name}' is not supported. " +
                "Use a property or add an explicit method handler.");
        }

        return itemMethod.Invoke(item, args);
    }

    private static MethodInfo? Resolve(Type itemType, MethodInfo contractMethod)
    {
        if (MethodCache.TryGetValue((itemType, contractMethod), out var cached))
        {
            return cached;
        }

        var found = FindMethod(itemType, contractMethod);
        return found is null
            ? null
            : MethodCache.GetOrAdd((itemType, contractMethod), found);
    }

    private static MethodInfo? FindMethod(Type itemType, MethodInfo contractMethod) =>
        itemType.GetMethod(
            contractMethod.Name,
            BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            types: contractMethod.GetParameters().Select(parameter => parameter.ParameterType).ToArray(),
            modifiers: null);
}
