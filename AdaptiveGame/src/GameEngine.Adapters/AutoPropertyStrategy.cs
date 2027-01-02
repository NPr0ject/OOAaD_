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
        return Readers[property is not null](item, key, property);
    }

    private static readonly IReadOnlyDictionary<bool, Func<IGameItem, PropertyKey, PropertyInfo?, object?>> Readers =
        new Dictionary<bool, Func<IGameItem, PropertyKey, PropertyInfo?, object?>>
        {
            [true] = (item, _, property) => property!.GetValue(item),
            [false] = (item, key, _) => item.Properties.ValueOr(key.PropertyName, () => new InvalidOperationException(
                $"Cannot read property '{key}': item '{item.Id}' of type '{item.Type}' " +
                "has neither a public CLR property nor a property bag entry.")),
        };

    public void Write(IGameItem item, PropertyKey key, object? value)
    {
        var property = FindProperty(item.GetType(), key.PropertyName);
        Require.That(property is null || property.CanWrite, () => new InvalidOperationException(
            $"Cannot write property '{key}': CLR property " +
            $"'{property!.DeclaringType?.FullName}.{property.Name}' is read-only."));

        // Найдено CLR-свойство — пишем в него, property bag не трогаем;
        // иначе запись уходит в property bag изменяемого объекта.
        _ = property is not null
            && Flow.Once(() => property.SetValue(item, Coerce(value, property.PropertyType)));
        _ = property is not null || Flow.Once(() => WriteToBag(item, key, value));
    }

    private static void WriteToBag(IGameItem item, PropertyKey key, object? value)
    {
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
            null => Defaults[targetType.IsValueType && Nullable.GetUnderlyingType(targetType) is null](targetType),
            _ when targetType.IsInstanceOfType(value) => value,
            _ when underlying.IsEnum => Enum.Parse(underlying, value.ToString()!, ignoreCase: true),
            _ => Convert.ChangeType(value, underlying)
        };
    }

    private static readonly IReadOnlyDictionary<bool, Func<Type, object?>> Defaults =
        new Dictionary<bool, Func<Type, object?>>
        {
            [true] = type => Activator.CreateInstance(type),
            [false] = _ => null,
        };
}
