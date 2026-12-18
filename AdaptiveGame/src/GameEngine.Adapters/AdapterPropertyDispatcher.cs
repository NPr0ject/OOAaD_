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

        if (method.IsSpecialName &&
            (method.Name.StartsWith("get_", StringComparison.Ordinal) ||
             method.Name.StartsWith("set_", StringComparison.Ordinal)))
        {
            propertyName = method.Name[4..];
            return true;
        }

        propertyName = string.Empty;
        return false;
    }

    public object? Invoke(
        MethodInfo method,
        string propertyName,
        Type contractType,
        IGameItem item,
        object?[] args)
    {
        if (method.Name.StartsWith("get_", StringComparison.Ordinal))
        {
            return Read(item, contractType, propertyName, method.ReturnType);
        }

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
        var value = args is { Length: > 0 } ? args[0] : null;
        WriteWithInheritance(item, contractType, propertyName, value);
    }

    private object? ReadWithInheritance(IGameItem item, Type contractType, string propertyName)
    {
        foreach (var key in EnumerateKeys(contractType, propertyName))
        {
            if (_reader.TryRead(item, key, out var value))
            {
                return value;
            }
        }

        return _reader.Read(item, PropertyKey.For(contractType, propertyName));
    }

    private void WriteWithInheritance(
        IGameItem item,
        Type contractType,
        string propertyName,
        object? value)
    {
        foreach (var key in EnumerateKeys(contractType, propertyName))
        {
            if (_writer.TryWrite(item, key, value))
            {
                return;
            }
        }

        _writer.Write(item, PropertyKey.For(contractType, propertyName), value);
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
