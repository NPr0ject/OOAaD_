using System.Reflection;

namespace GameEngine.ArchTests.Architecture;

/// <summary>
/// Обход графа типов, достижимых из «корней» через публичные свойства и поля
/// (NFR-08: что реально попадает в snapshot). Типы BCL не раскрываются дальше —
/// интересны только типы движка, но запрещённые типы проверяются на каждом шаге.
/// </summary>
internal static class EngineTypeGraph
{
    private static readonly Type[] ForbiddenTypes =
    {
        typeof(Type),
        typeof(PropertyInfo),
        typeof(MethodInfo),
        typeof(IServiceProvider)
    };

    /// <summary>Типы движка, достижимые от корней: тип → путь от корня.</summary>
    internal static IReadOnlyDictionary<Type, string> Reachable(IEnumerable<Type> roots)
    {
        var paths = new Dictionary<Type, string>();
        var queue = new Queue<(Type Type, string Path)>();
        foreach (var root in roots)
        {
            queue.Enqueue((root, DisplayName(root)));
        }

        while (queue.Count > 0)
        {
            var (type, path) = queue.Dequeue();
            if (!paths.TryAdd(type, path))
            {
                continue;
            }

            foreach (var (memberType, memberPath) in PublicMemberTypes(type))
            {
                foreach (var inner in Unwrap(memberType))
                {
                    if (IsEngineType(inner) && !paths.ContainsKey(inner))
                    {
                        queue.Enqueue((inner, memberPath));
                    }
                }
            }
        }

        return paths;
    }

    /// <summary>Публичные свойства и поля типа (только объявленные в нём).</summary>
    internal static IEnumerable<(Type Type, string Path)> PublicMemberTypes(Type type)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        foreach (var property in type.GetProperties(flags))
        {
            yield return (property.PropertyType, $"{DisplayName(type)}.{property.Name}");
        }

        foreach (var field in type.GetFields(flags))
        {
            yield return (field.FieldType, $"{DisplayName(type)}.{field.Name}");
        }
    }

    /// <summary>Все типы, входящие в член (массив, Nullable, generic-аргументы).</summary>
    internal static IEnumerable<Type> Unwrap(Type type)
    {
        yield return type;

        if (type.HasElementType && type.GetElementType() is { } element)
        {
            foreach (var inner in Unwrap(element))
            {
                yield return inner;
            }
        }

        foreach (var argument in type.GetGenericArguments())
        {
            foreach (var inner in Unwrap(argument))
            {
                yield return inner;
            }
        }
    }

    /// <summary>
    /// Описание нарушения NFR-08/FR-14 для типа члена или null, если тип допустим.
    /// Запрещены делегаты, Func/Action, Type, PropertyInfo, MethodInfo,
    /// IServiceProvider — всё, что нельзя или опасно сериализовать.
    /// </summary>
    internal static string? DescribeForbidden(Type type)
    {
        if (typeof(Delegate).IsAssignableFrom(type))
        {
            return $"делегат '{DisplayName(type)}' (FR-14: делегаты не сериализуются)";
        }

        if (ForbiddenTypes.Contains(type))
        {
            return $"тип '{DisplayName(type)}' (FR-14/AC-10: Type/PropertyInfo/MethodInfo/IServiceProvider " +
                   "в snapshot не сериализуются)";
        }

        if (type.HasElementType && type.GetElementType() is { } element)
        {
            return DescribeForbidden(element);
        }

        foreach (var argument in type.GetGenericArguments())
        {
            var nested = DescribeForbidden(argument);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    internal static bool IsEngineType(Type type) =>
        type.Assembly.GetName().Name?.StartsWith("GameEngine.", StringComparison.Ordinal) == true;

    internal static string DisplayName(Type type) => type.FullName ?? type.Name;
}
