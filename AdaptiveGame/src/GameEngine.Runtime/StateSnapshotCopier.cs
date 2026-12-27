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

        // Переписываются только элементы ссылочных типов, не строк:
        // значимые элементы и строки Clone уже скопировал.
        foreach (var index in Enumerable.Range(0, source.Length)
            .Where(position =>
                !elementType.IsValueType &&
                elementType != typeof(string)))
        {
            copy.SetValue(Copy(source.GetValue(index)), index);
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
        var target = CreateEmptyTarget(source) as T;
        // Наполнение отложено до появления цели: когда тип воссоздать нельзя,
        // возвращается исходный контейнер без копирования.
        new[] { target }
            .Where(filled => filled is not null)
            .ToList()
            .ForEach(filled => copyEntries(source, filled!));
        return target ?? source;
    }

    private static object CopySequence(IEnumerable source)
    {
        var type = source.GetType();
        var elementType = SequenceElementType(type);
        var addMethod = AddMethodLookups[elementType is not null](
            type, elementType!);
        var target = EmptyTargets[addMethod is not null](source);

        return SequenceTargets[target is null || addMethod is null](source, target, addMethod, elementType);
    }

    /// <summary>
    /// Цель копии последовательности: контейнер с методом <c>Add</c> наполняется
    /// копиями; ленивая последовательность или контейнер без <c>Add</c>
    /// материализуется в <c>List&lt;object?&gt;</c> — содержимое копируется,
    /// исходный тип последовательности не сохраняется.
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Func<IEnumerable, object?, MethodInfo?, Type?, object>> SequenceTargets =
        new Dictionary<bool, Func<IEnumerable, object?, MethodInfo?, Type?, object>>
        {
            // Ленивая последовательность или контейнер без Add: материализация в список.
            [true] = (source, _, _, _) => source.Cast<object?>().Select(Copy).ToList(),

            // Контейнер с Add: элементы копируются в новый контейнер того же типа.
            [false] = (source, target, addMethod, elementType) =>
            {
                foreach (var item in source)
                {
                    addMethod!.Invoke(target!, new[] { Adapt(Copy(item), item, elementType) });
                }

                return target!;
            },
    };

    /// <summary>Метод <c>Add</c> ищется, только когда тип элемента известен.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<Type, Type, MethodInfo?>> AddMethodLookups =
        new Dictionary<bool, Func<Type, Type, MethodInfo?>>
        {
            [true] = (type, elementType) => type.GetMethod(
                "Add",
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: new[] { elementType },
                modifiers: null),
            [false] = (_, _) => null,
        };

    /// <summary>Пустая цель нужна только под метод <c>Add</c>.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<IEnumerable, object?>> EmptyTargets =
        new Dictionary<bool, Func<IEnumerable, object?>>
        {
            [true] = source => CreateEmptyTarget(source),
            [false] = _ => null,
        };

    /// <summary>
    /// Копия значения, пригодная для контейнера с известным типом элемента. Если
    /// копия перестала подходить по типу (последовательность материализована в
    /// <c>List&lt;object?&gt;</c>), берётся исходное значение: тип элементов
    /// контейнера снимок не подменяет молча.
    /// </summary>
    private static object? Adapt(object? copied, object? original, Type? elementType) =>
        AdaptStrategies[
            copied is not null &&
            elementType is not null &&
            !elementType.IsInstanceOfType(copied)](copied, original, elementType);

    private static readonly IReadOnlyDictionary<bool, Func<object?, object?, Type?, object?>> AdaptStrategies =
        new Dictionary<bool, Func<object?, object?, Type?, object?>>
        {
            // копия не подходит по типу — в контейнер пишется оригинал
            [true] = (_, original, _) => original,
            [false] = (copied, _, _) => copied,
        };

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
        var comparer = comparerProperty?.GetValue(source);

        return ComparerConstructors[
            comparerProperty is not null &&
            comparer is not null &&
            type.GetConstructor(new[] { comparerProperty.PropertyType }) is { }](
                type,
                comparerProperty!,
                comparer)
            ?? type.GetConstructor(Type.EmptyTypes)?.Invoke(null);
    }

    /// <summary>Компаратор переносится в копию: lookup сохраняет регистрозависимость.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<Type, PropertyInfo, object?, object?>> ComparerConstructors =
        new Dictionary<bool, Func<Type, PropertyInfo, object?, object?>>
        {
            [true] = (type, comparerProperty, comparer) =>
                type.GetConstructor(new[] { comparerProperty.PropertyType })!
                    .Invoke(new[] { comparer }),
            [false] = (_, _, _) => null,
        };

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
        ElementTypeSelectors[type.IsArray](type);

    /// <summary>У массива тип элемента собственный, у последовательностей — из интерфейса.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<Type, Type?>> ElementTypeSelectors =
        new Dictionary<bool, Func<Type, Type?>>
        {
            [true] = type => type.GetElementType(),
            [false] = type => type.GetInterfaces()
                .Prepend(type)
                .Where(candidate =>
                    candidate.IsGenericType &&
                    candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                .Select(candidate => candidate.GetGenericArguments()[0])
                .FirstOrDefault(),
        };
}
