using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;

namespace GameEngine.Runtime;

/// <summary>
/// Каноническая (детерминированная) запись аргументов команды для idempotency
/// key. В отличие от <c>JsonSerializer.Serialize</c> результат не зависит от
/// порядка ключей словаря, от культуры потока и от формы значения:
/// <list type="bullet">
/// <item>любой словарь (<see cref="IDictionary"/>, в том числе необобщённый, и
/// <see cref="IDictionary{TKey,TValue}"/> с любым типом значения, включая
/// <c>Dictionary&lt;string,string&gt;</c> и <c>Dictionary&lt;string,double&gt;</c>)
/// разбирается до ветки <see cref="IEnumerable"/>; ключи рекурсивно сортируются
/// по <see cref="StringComparer.Ordinal"/>, значения пишутся рекурсивно;</item>
/// <item>последовательности пар ключ-значение, которые не реализуют
/// <see cref="IDictionary"/>, тоже пишутся как словарь с сортировкой ключей;</item>
/// <item>числа, даты и <see cref="Guid"/> пишутся инвариантно к культуре; у
/// дробных типов есть собственный суффикс (<c>f</c> — float, <c>m</c> —
/// decimal), а целые записываются инвариантными десятичными цифрами;</item>
/// <item>порядок элементов последовательностей сохраняется — он семантически
/// значим;</item>
/// <item>значения неизвестных типов пишутся как полное имя типа и значение,
/// отформатированное инвариантно, чтобы ключ не зависел от хеш-кода и культуры
/// потока.</item>
/// </list>
/// Тип значения входит в каноническую запись: <c>1</c> (int) и <c>1.0</c>
/// (double) дают разные ключи, потому что тип аргумента — часть описания
/// команды.
/// </summary>
internal static class CanonicalJson
{
    /// <summary>Каноническая запись булевых значений.</summary>
    private static readonly IReadOnlyDictionary<bool, string> BooleanText =
        new Dictionary<bool, string>
        {
            [true] = "true",
            [false] = "false",
        };

    public static string Write(object? value)
    {
        var builder = new StringBuilder();
        WriteValue(builder, value);
        return builder.ToString();
    }

    private static void WriteValue(StringBuilder builder, object? value)
    {
        switch (value)
        {
            case null:
                builder.Append("null");
                return;
            case bool flag:
                builder.Append(BooleanText[flag]);
                return;
            case string text:
                WriteString(builder, text);
                return;
            case char character:
                WriteString(builder, character.ToString());
                return;
            case Enum enumeration:
                WriteString(builder, FormatEnum(enumeration));
                return;
            case Guid guid:
                WriteString(builder, guid.ToString("D", CultureInfo.InvariantCulture));
                return;
            case DateTime dateTime:
                WriteString(builder, dateTime.ToString("O", CultureInfo.InvariantCulture));
                return;
            case DateTimeOffset dateTimeOffset:
                WriteString(builder, dateTimeOffset.ToString("O", CultureInfo.InvariantCulture));
                return;
            case float single:
                builder.Append(FormatFloating(single) + "f");
                return;
            case double number:
                builder.Append(FormatFloating(number));
                return;
            case decimal decimalNumber:
                builder.Append(FormatDecimal(decimalNumber));
                return;
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;

            // Словари разбираются до IEnumerable: иначе их элементы попадают в
            // массив как KeyValuePair и порядок вставки ключей утекает в ключ
            // идемпотентности.
            case IDictionary dictionary:
                WriteEntries(builder, DictionaryEntries(dictionary));
                return;
            case IEnumerable enumerable:
                WriteEnumerable(builder, enumerable);
                return;
            default:
                WriteString(builder, FormatUnknown(value));
                return;
        }
    }

    private static void WriteEnumerable(StringBuilder builder, IEnumerable values)
    {
        // Accessors вычисляются заранее: разбор типа чистый, без эффектов.
        var accessors = TryGetPairAccessors(values);
        EnumerableWriters[accessors is not null](builder, values, accessors);
    }

    /// <summary>
    /// Пары пишутся как словарь с сортировкой ключей, обычные
    /// последовательности — как массив.
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Action<StringBuilder, IEnumerable, (PropertyInfo Key, PropertyInfo Value)?>> EnumerableWriters =
        new Dictionary<bool, Action<StringBuilder, IEnumerable, (PropertyInfo Key, PropertyInfo Value)?>>
        {
            [true] = (builder, values, accessors) =>
            {
                var (keyProperty, valueProperty) = accessors.GetValueOrDefault();
                WriteEntries(builder, PairEntries(values, keyProperty, valueProperty));
            },
            [false] = (builder, values, _) => WriteArray(builder, values),
        };

    private static void WriteEntries(
        StringBuilder builder,
        IEnumerable<(string Key, object? Value)> entries)
    {
        WriteCollection(builder, '{', '}', entries.OrderBy(entry => entry.Key, StringComparer.Ordinal),
            static (output, entry) =>
            {
                WriteString(output, entry.Key);
                output.Append(':');
                WriteValue(output, entry.Value);
            });
    }

    /// <summary>
    /// Пары любого <see cref="IDictionary"/>, включая необобщённый и
    /// <see cref="Dictionary{TKey,TValue}"/> с типизированными значениями
    /// (<c>Dictionary&lt;string,string&gt;</c> тоже реализует
    /// <see cref="IDictionary"/>).
    /// </summary>
    private static IEnumerable<(string Key, object? Value)> DictionaryEntries(
        IDictionary dictionary)
    {
        foreach (DictionaryEntry entry in dictionary)
        {
            yield return (
                Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty,
                entry.Value);
        }
    }

    /// <summary>
    /// Пары последовательности, элементы которой — <see cref="KeyValuePair{TKey,TValue}"/>,
    /// но сама она не реализует <see cref="IDictionary"/>
    /// (например, произвольная read-only реализация словаря).
    /// </summary>
    private static IEnumerable<(string Key, object? Value)> PairEntries(
        IEnumerable values,
        PropertyInfo keyProperty,
        PropertyInfo valueProperty)
    {
        foreach (var item in values.Cast<object?>().Where(item => item is not null))
        {
            yield return (
                Convert.ToString(keyProperty.GetValue(item), CultureInfo.InvariantCulture)
                    ?? string.Empty,
                valueProperty.GetValue(item));
        }
    }

    private static (PropertyInfo Key, PropertyInfo Value)? TryGetPairAccessors(IEnumerable values)
    {
        var elementType = values.GetType()
            .GetInterfaces()
            .FirstOrDefault(candidate =>
                candidate.IsGenericType &&
                candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            ?.GetGenericArguments()[0];

        return PairAccessorFactories[
            elementType is not null &&
            elementType.IsGenericType &&
            elementType.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)](elementType!);
    }

    /// <summary>Тип элемента — <c>KeyValuePair&lt;,&gt;</c>: доступны акцессоры пары.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<Type, (PropertyInfo Key, PropertyInfo Value)?>> PairAccessorFactories =
        new Dictionary<bool, Func<Type, (PropertyInfo Key, PropertyInfo Value)?>>
        {
            [true] = elementType => (
                elementType.GetProperty("Key")!,
                elementType.GetProperty("Value")!),
            [false] = _ => null,
        };

    private static void WriteArray(StringBuilder builder, IEnumerable values) =>
        WriteCollection(builder, '[', ']', EnumerateValues(values), WriteValue);

    // Preserve the non-generic enumerator even for collections with multiple views.
    private static IEnumerable<object?> EnumerateValues(IEnumerable values)
    {
        foreach (var value in values)
        {
            yield return value;
        }
    }

    private static void WriteCollection<T>(
        StringBuilder builder, char open, char close, IEnumerable<T> items, Action<StringBuilder, T> write)
    {
        builder.Append(open);
        // Разделитель дописывается перед каждым элементом, кроме первого:
        // после первой записи separator становится запятой.
        var separator = string.Empty;
        foreach (var item in items)
        {
            builder.Append(separator);
            separator = ",";
            write(builder, item);
        }

        builder.Append(close);
    }

    private static void WriteString(StringBuilder builder, string value)
    {
        builder.Append('"');

        foreach (var character in value)
        {
            builder.Append(Escape(character));
        }

        builder.Append('"');
    }

    /// <summary>Экранирование одного символа по канону JSON.</summary>
    private static string Escape(char character) => character switch
    {
        '"' => "\\\"",
        '\\' => "\\\\",
        '\b' => "\\b",
        '\f' => "\\f",
        '\n' => "\\n",
        '\r' => "\\r",
        '\t' => "\\t",
        // Прочие управляющие символы — шестнадцатеричной escape-последовательностью
        var other when other < ' ' =>
            "\\u" + ((int)other).ToString("x4", CultureInfo.InvariantCulture),
        _ => character.ToString()
    };

    private static string FormatEnum(Enum value) =>
        Enum.GetName(value.GetType(), value)
        ?? Convert.ToString(value, CultureInfo.InvariantCulture)
        ?? string.Empty;

    private static string FormatFloating<T>(T value) where T : IFloatingPointIeee754<T> =>
        FloatingPointFormats[T.IsFinite(value)](value.ToString("R", CultureInfo.InvariantCulture));

    /// <summary>Конечное значение получает дробную часть, бесконечности — нет.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string, string>> FloatingPointFormats =
        new Dictionary<bool, Func<string, string>>
        {
            [true] = EnsureDecimalPoint,
            [false] = text => text,
        };

    private static string FormatDecimal(decimal value) =>
        EnsureDecimalPoint(value.ToString(CultureInfo.InvariantCulture)) + "m";

    /// <summary>
    /// Дополняет запись числа дробной частью, чтобы целое и дробное значения не
    /// давали одинаковый ключ (<c>1</c> и <c>1.0</c>).
    /// </summary>
    private static string EnsureDecimalPoint(string text) =>
        DecimalPointSuffix[
            text.Contains('.') || text.Contains('e') || text.Contains('E')](text);

    /// <summary>Запись уже содержит дробную часть или экспоненту — суффикс не нужен.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string, string>> DecimalPointSuffix =
        new Dictionary<bool, Func<string, string>>
        {
            [true] = text => text,
            [false] = text => text + ".0",
        };

    /// <summary>
    /// Значение неизвестного типа: полное имя типа и инвариантное представление.
    /// </summary>
    private static string FormatUnknown(object value) =>
        $"{value.GetType().FullName}:" +
        $"{Convert.ToString(value, CultureInfo.InvariantCulture)}";
}
