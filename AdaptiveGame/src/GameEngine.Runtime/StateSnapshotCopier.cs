using System.Collections;
using System.Reflection;

namespace GameEngine.Runtime;

/// <summary>
/// Глубокое копирование значения свойства для снимка состояния транзакции
/// (FR-13, находка №7 из docs/reviewer-report.md §4.3). Поверхностной копии
/// property bag недостаточно: если команда или правило мутирует изменяемое
/// значение на месте (<c>List&lt;string&gt;</c>, словарь, массив), такая мутация
/// переживёт откат, потому что снимок и мир ссылались на один объект.
/// <para>Что копируется:</para>
/// <list type="bullet">
/// <item><description>массивы — в массив того же типа элемента, элементы
/// копируются рекурсивно (массивы значений и строк клонируются целиком);</description></item>
/// <item><description><see cref="IDictionary"/> (в том числе
/// <c>Dictionary&lt;string,string&gt;</c>, <c>Dictionary&lt;string,double&gt;</c>) —
/// в новый экземпляр того же типа; если у типа есть свойство <c>Comparer</c>,
/// компаратор ключей переносится, поэтому регистронезависимый lookup после
/// отката сохраняется;</description></item>
/// <item><description><see cref="IList"/> — в новый экземпляр того же типа
/// (<c>List&lt;T&gt;</c> и наследники);</description></item>
/// <item><description>прочие <see cref="IEnumerable"/> (кроме <see cref="string"/>) —
/// в новый экземпляр того же типа, если у типа есть открытый <c>Add(элемент)</c>
/// (<c>HashSet&lt;T&gt;</c> и подобные); иначе последовательность
/// материализуется в <c>List&lt;object?&gt;</c> (ленивый LINQ-запрос,
/// <c>Queue&lt;T&gt;</c>, <c>LinkedList&lt;T&gt;</c>), то есть содержимое
/// копируется, а исходный тип последовательности — нет;</description></item>
/// <item><description>значения значимых типов — как есть: boxing уже копирует
/// <see cref="string"/>, числа, <see cref="bool"/>, перечисления,
/// <see cref="Guid"/>, <see cref="DateTime"/>,
/// <see cref="GameEngine.Abstractions.Vector2"/> и другие
/// <c>readonly struct</c>.</description></item>
/// </list>
/// <para>Ограничение (осознанное, а не забытое): произвольные пользовательские
/// ссылочные объекты в property bag (<c>class</c>, а не контейнер) копировать
/// нельзя — у них нет ни контракта клонирования, ни гарантии, что копия
/// сохранит поведение. Такие значения снимок сохраняет <b>по ссылке</b>, поэтому
/// транзакция откатывает «контейнеры и их содержимое», но не мутацию на месте
/// произвольного пользовательского мутабельного объекта. Проверить границу
/// можно через <see cref="IsDeeplyCopied"/>: значение, для которого метод вернул
/// <c>false</c>, откат не защитит от мутации на месте. Копирование бросать
/// ошибку здесь не должно: снимок обязан работать с любым property bag, а не
/// запрещать законные миры ценой собственного падения.</para>
/// </summary>
public static class StateSnapshotCopier
{
    /// <summary>
    /// Возвращает независимую от оригинала копию значения (см. список
    /// копируемых случаев в описании класса). Для значений, которые копировать
    /// нечем, возвращается сам оригинал.
    /// </summary>
    public static object? Copy(object? value) => value switch
    {
        null => null,

        // string идёт раньше IEnumerable: иначе строка превратилась бы в список
        // символов.
        string => value,
        _ when value.GetType().IsValueType => value,

        // Словари и массивы разбираются до IList/IEnumerable: Dictionary<,>
        // реализует IEnumerable, а массив — IList.
        IDictionary dictionary => CopyDictionary(dictionary),
        Array array => CopyArray(array),
        IList list => CopyList(list),
        IEnumerable sequence => CopySequence(sequence),

        // Прочие ссылочные типы — документированное ограничение класса.
        _ => value
    };

    /// <summary>
    /// Признак того, что <see cref="Copy"/> действительно копирует значение и
    /// содержимое его контейнеров: <c>false</c> означает «значение осталось по
    /// ссылке, и мутация на месте переживёт откат» (пользовательский
    /// мутабельный объект либо контейнер с типом, который нельзя воссоздать).
    /// </summary>
    public static bool IsDeeplyCopied(object? value) => value switch
    {
        null => true,
        string => true,
        _ when value.GetType().IsValueType => true,
        IDictionary dictionary => CreateEmptyTarget(dictionary) is IDictionary,
        Array => true,
        IList list => CreateEmptyTarget(list) is IList,
        IEnumerable => true,
        _ => false
    };

    private static object CopyDictionary(IDictionary source) =>
        CopyContainer(source, static (original, target) =>
        {
            var valueType = DictionaryValueType(original.GetType());
            foreach (DictionaryEntry entry in original)
            {
                target[entry.Key] = Adapt(Copy(entry.Value), entry.Value, valueType);
            }
        });

    private static object CopyArray(Array source)
    {
        // Clone сохраняет тип, размерность и элементы; копии нужны только
        // ссылочным элементам.
        var copy = (Array)source.Clone();
        var elementType = source.GetType().GetElementType() ?? typeof(object);

        if (elementType.IsValueType || elementType == typeof(string))
        {
            return copy;
        }

        var index = 0;
        while (index < source.Length)
        {
            copy.SetValue(Copy(source.GetValue(index)), index);
            index++;
        }

        return copy;
    }

    private static object CopyList(IList source) =>
        CopyContainer(source, static (original, target) =>
        {
            var elementType = SequenceElementType(original.GetType());
            foreach (var item in original)
            {
                target.Add(Adapt(Copy(item), item, elementType));
            }
        });

    private static T CopyContainer<T>(T source, Action<T, T> copyEntries) where T : class
    {
        if (CreateEmptyTarget(source) is not T target)
        {
            return source;
        }

        copyEntries(source, target);
        return target;
    }

    private static object CopySequence(IEnumerable source)
    {
        var type = source.GetType();
        var elementType = SequenceElementType(type);
        var addMethod = elementType is null
            ? null
            : type.GetMethod(
                "Add",
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: new[] { elementType },
                modifiers: null);
        var target = addMethod is null ? null : CreateEmptyTarget(source);

        if (target is null || addMethod is null)
        {
            // Ленивая последовательность или контейнер без Add: содержимое
            // копируется, исходный тип последовательности не сохраняется.
            return source.Cast<object?>().Select(Copy).ToList();
        }

        foreach (var item in source)
        {
            addMethod.Invoke(target, new[] { Adapt(Copy(item), item, elementType) });
        }

        return target;
    }

    /// <summary>
    /// Копия значения, пригодная для контейнера с известным типом элемента. Если
    /// копия перестала подходить по типу (последовательность материализована в
    /// <c>List&lt;object?&gt;</c>), берётся исходное значение: тип элементов
    /// контейнера снимок не подменяет молча.
    /// </summary>
    private static object? Adapt(object? copied, object? original, Type? elementType) =>
        copied is null || elementType is null || elementType.IsInstanceOfType(copied)
            ? copied
            : original;

    /// <summary>
    /// Пустой экземпляр того же типа: для контейнеров с <c>Comparer</c>
    /// (словари, множества) — через конструктор с компаратором, иначе через
    /// конструктор по умолчанию. <c>null</c> — тип воссоздать нельзя.
    /// </summary>
    private static object? CreateEmptyTarget(object source)
    {
        var type = source.GetType();
        var comparerProperty = type.GetProperty(
            "Comparer",
            BindingFlags.Public | BindingFlags.Instance);

        if (comparerProperty is not null)
        {
            var comparer = comparerProperty.GetValue(source);
            var constructor = comparer is null
                ? null
                : type.GetConstructor(new[] { comparerProperty.PropertyType });

            if (constructor is not null)
            {
                return constructor.Invoke(new[] { comparer });
            }
        }

        return type.GetConstructor(Type.EmptyTypes)?.Invoke(null);
    }

    /// <summary>Тип значения обобщённого словаря (<c>IDictionary&lt;K,V&gt;</c>).</summary>
    private static Type? DictionaryValueType(Type type) =>
        type.GetInterfaces()
            .Prepend(type)
            .Where(candidate =>
                candidate.IsGenericType &&
                candidate.GetGenericTypeDefinition() == typeof(IDictionary<,>))
            .Select(candidate => candidate.GetGenericArguments()[1])
            .FirstOrDefault();

    /// <summary>Тип элемента последовательности (<c>IEnumerable&lt;T&gt;</c>).</summary>
    private static Type? SequenceElementType(Type type) =>
        type.IsArray
            ? type.GetElementType()
            : type.GetInterfaces()
                .Prepend(type)
                .Where(candidate =>
                    candidate.IsGenericType &&
                    candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                .Select(candidate => candidate.GetGenericArguments()[0])
                .FirstOrDefault();
}
