using System.Reflection;
using GameEngine.Abstractions;

namespace GameEngine.Adapters;

/// <summary>
/// Property-dispatch адаптера: читает через <see cref="IGameItemPropertyReader"/>,
/// пишет через <see cref="IGameItemPropertyWriter"/> и ищет ключ по базовым
/// контрактам. Отделён от method-dispatch (SRP, находка №16).
/// </summary>
internal sealed class AdapterPropertyDispatcher
{
    private readonly IGameItemPropertyReader _reader;
    private readonly IGameItemPropertyWriter _writer;

    public AdapterPropertyDispatcher(
        IGameItemPropertyReader reader,
        IGameItemPropertyWriter writer)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    /// <summary>Является ли метод интерфейса аксессором свойства.</summary>
    public static bool IsPropertyAccessor(MethodInfo method, out string propertyName)
    {
        ArgumentNullException.ThrowIfNull(method);

        var isAccessor = method.IsSpecialName &&
            (method.Name.StartsWith("get_", StringComparison.Ordinal) ||
             method.Name.StartsWith("set_", StringComparison.Ordinal));
        var name = string.Empty;
        _ = !isAccessor || Flow.Once(() => name = method.Name[4..]);
        propertyName = name;
        return isAccessor;
    }

    public object? Invoke(
        MethodInfo method,
        string propertyName,
        Type contractType,
        IGameItem item,
        object?[] args) =>
        Invokers[method.Name.StartsWith("get_", StringComparison.Ordinal)](
            this, method, propertyName, contractType, item, args);

    private static readonly IReadOnlyDictionary<bool,
        Func<AdapterPropertyDispatcher, MethodInfo, string, Type, IGameItem, object?[], object?>> Invokers =
        new Dictionary<bool,
            Func<AdapterPropertyDispatcher, MethodInfo, string, Type, IGameItem, object?[], object?>>
        {
            [true] = (dispatcher, method, propertyName, contractType, item, _) =>
                dispatcher.Read(item, contractType, propertyName, method.ReturnType),
            [false] = (dispatcher, method, propertyName, contractType, item, args) =>
                dispatcher.WriteAndReturnNull(item, contractType, propertyName, args),
        };

    private object? WriteAndReturnNull(
        IGameItem item,
        Type contractType,
        string propertyName,
        object?[] args)
    {
        Write(item, contractType, propertyName, args);
        return null;
    }

    private object? Read(
        IGameItem item,
        Type contractType,
        string propertyName,
        Type returnType)
    {
        var value = ReadWithInheritance(item, contractType, propertyName);
        return AutoPropertyStrategy.Coerce(value, returnType);
    }

    private void Write(
        IGameItem item,
        Type contractType,
        string propertyName,
        object?[] args)
    {
        var value = args.FirstOrDefault();
        WriteWithInheritance(item, contractType, propertyName, value);
    }

    private object? ReadWithInheritance(IGameItem item, Type contractType, string propertyName) =>
        AccessWithInheritance(contractType, propertyName,
            (PropertyKey key, out object? value) => _reader.TryRead(item, key, out value),
            key => _reader.Read(item, key));

    private void WriteWithInheritance(IGameItem item, Type contractType, string propertyName, object? value) =>
        AccessWithInheritance(contractType, propertyName,
            (PropertyKey key, out bool handled) => handled = _writer.TryWrite(item, key, value),
            key =>
            {
                _writer.Write(item, key, value);
                return true;
            });

    private delegate bool TryAccess<T>(PropertyKey key, out T result);

    private static T AccessWithInheritance<T>(
        Type contractType, string propertyName, TryAccess<T> tryAccess, Func<PropertyKey, T> fallback)
    {
        // Первая стратегия, обработавшая ключ, возвращает результат; если не
        // обработал никто — fallback по ключу самого контракта.
        foreach (var (_, result) in EnumerateKeys(contractType, propertyName)
                     .Select(key => AttemptAccess(tryAccess, key))
                     .Where(attempt => attempt.Handled))
        {
            return result;
        }

        return fallback(PropertyKey.For(contractType, propertyName));
    }

    private static (bool Handled, T Result) AttemptAccess<T>(TryAccess<T> tryAccess, PropertyKey key)
    {
        var handled = tryAccess(key, out var result);
        return (handled, result);
    }

    private static IEnumerable<PropertyKey> EnumerateKeys(Type contractType, string propertyName)
    {
        yield return PropertyKey.For(contractType, propertyName);

        foreach (var contract in contractType.GetInterfaces())
        {
            yield return PropertyKey.For(contract, propertyName);
        }

        var baseType = contractType.BaseType;
        while (baseType is not null)
        {
            yield return PropertyKey.For(baseType, propertyName);
            baseType = baseType.BaseType;
        }
    }
}
