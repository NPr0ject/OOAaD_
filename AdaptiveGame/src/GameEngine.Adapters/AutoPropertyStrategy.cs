using System.Collections.Concurrent;
using System.Reflection;
using GameEngine.Abstractions;

namespace GameEngine.Adapters;

/// <summary>
/// Автоматическая стратегия: сначала ищет публичное CLR-свойство по имени
/// (включая базовые типы), затем запись в PropertyBag.
/// </summary>
public sealed class AutoPropertyStrategy : IPropertyStrategy
{
    private static readonly ConcurrentDictionary<(Type Type, string Name), PropertyInfo?> Cache =
        new();

    public object? Read(IGameItem item, PropertyKey key)
    {
        ArgumentNullException.ThrowIfNull(item);

        var property = FindProperty(item.GetType(), key.PropertyName);
        if (property is not null)
        {
            return property.GetValue(item);
        }

        return item.Properties.ValueOr(key.PropertyName, () => new InvalidOperationException(
            $"Cannot read property '{key}': item '{item.Id}' of type '{item.Type}' " +
            "has neither a public CLR property nor a property bag entry."));
    }

    public void Write(IGameItem item, PropertyKey key, object? value)
    {
        ArgumentNullException.ThrowIfNull(item);

        var property = FindProperty(item.GetType(), key.PropertyName);
        if (property is not null)
        {
            Require.That(property.CanWrite, () => new InvalidOperationException(
                $"Cannot write property '{key}': CLR property " +
                $"'{property.DeclaringType?.FullName}.{property.Name}' is read-only."));

            property.SetValue(item, Coerce(value, property.PropertyType));
            return;
        }

        Require.That(item is IMutableGameItem, () => new InvalidOperationException(
            $"Cannot write property '{key}': item '{item.Id}' of type '{item.Type}' " +
            "has no public CLR property."));
        ((IMutableGameItem)item).SetProperty(key.PropertyName, value);
    }

    private static PropertyInfo? FindProperty(Type type, string name) =>
        Cache.GetOrAdd((type, name), static key => SelfAndBaseTypes(key.Type)
            .Select(current => current.GetProperty(
                key.Name,
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase))
            .FirstOrDefault(property => property is not null));

    private static IEnumerable<Type> SelfAndBaseTypes(Type type)
    {
        var current = type;
        while (current is not null)
        {
            yield return current;
            current = current.BaseType;
        }
    }

    public static object? Coerce(object? value, Type targetType)
    {
        var underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;
        return value switch
        {
            null => targetType.IsValueType && Nullable.GetUnderlyingType(targetType) is null
                ? Activator.CreateInstance(targetType)
                : null,
            _ when targetType.IsInstanceOfType(value) => value,
            _ when underlying.IsEnum => Enum.Parse(underlying, value.ToString()!, ignoreCase: true),
            _ => Convert.ChangeType(value, underlying)
        };
    }
}
