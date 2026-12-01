using System.Collections;
using System.Globalization;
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
                builder.Append(flag ? "true" : "false");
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
                builder.Append(FormatSingle(single));
                return;
            case double number:
                builder.Append(FormatDouble(number));
                return;
            case decimal decimalNumber:
                builder.Append(FormatDecimal(decimalNumber));
                return;
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                builder.Append(FormatInteger(value));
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
        if (TryGetPairAccessors(values) is { } accessors)
        {
            WriteEntries(
                builder,
                PairEntries(values, accessors.Key, accessors.Value));
            return;
        }

        WriteArray(builder, values);
    }

    private static void WriteEntries(
        StringBuilder builder,
        IEnumerable<(string Key, object? Value)> entries)
    {
        builder.Append('{');
        var isFirst = true;

        foreach (var (key, value) in entries.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (!isFirst)
            {
                builder.Append(',');
            }

            isFirst = false;
            WriteString(builder, key);
            builder.Append(':');
            WriteValue(builder, value);
        }

        builder.Append('}');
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
        foreach (var item in values)
        {
            if (item is null)
            {
                continue;
            }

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

        if (elementType is null ||
            !elementType.IsGenericType ||
            elementType.GetGenericTypeDefinition() != typeof(KeyValuePair<,>))
        {
            return null;
        }

        return (
            elementType.GetProperty("Key")!,
            elementType.GetProperty("Value")!);
    }

    private static void WriteArray(StringBuilder builder, IEnumerable values)
    {
        builder.Append('[');
        var isFirst = true;

        foreach (var item in values)
        {
            if (!isFirst)
            {
                builder.Append(',');
            }

            isFirst = false;
            WriteValue(builder, item);
        }

        builder.Append(']');
    }

    private static void WriteString(StringBuilder builder, string value)
    {
        builder.Append('"');

        foreach (var character in value)
        {
            switch (character)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (character < ' ')
                    {
                        builder
                            .Append("\\u")
                            .Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
    }

    private static string FormatEnum(Enum value) =>
        Enum.GetName(value.GetType(), value)
        ?? Convert.ToString(value, CultureInfo.InvariantCulture)
        ?? string.Empty;

    private static string FormatInteger(object value) => value switch
    {
        sbyte number => number.ToString(CultureInfo.InvariantCulture),
        byte number => number.ToString(CultureInfo.InvariantCulture),
        short number => number.ToString(CultureInfo.InvariantCulture),
        ushort number => number.ToString(CultureInfo.InvariantCulture),
        int number => number.ToString(CultureInfo.InvariantCulture),
        uint number => number.ToString(CultureInfo.InvariantCulture),
        long number => number.ToString(CultureInfo.InvariantCulture),
        ulong number => number.ToString(CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
    };

    private static string FormatDouble(double value) =>
        double.IsNaN(value)
            ? "NaN"
            : double.IsPositiveInfinity(value)
                ? "Infinity"
                : double.IsNegativeInfinity(value)
                    ? "-Infinity"
                    : EnsureDecimalPoint(value.ToString("R", CultureInfo.InvariantCulture));

    private static string FormatSingle(float value) =>
        float.IsNaN(value)
            ? "NaNf"
            : float.IsPositiveInfinity(value)
                ? "Infinityf"
                : float.IsNegativeInfinity(value)
                    ? "-Infinityf"
                    : EnsureDecimalPoint(value.ToString("R", CultureInfo.InvariantCulture)) + "f";

    private static string FormatDecimal(decimal value) =>
        EnsureDecimalPoint(value.ToString(CultureInfo.InvariantCulture)) + "m";

    /// <summary>
    /// Дополняет запись числа дробной частью, чтобы целое и дробное значения не
    /// давали одинаковый ключ (<c>1</c> и <c>1.0</c>).
    /// </summary>
    private static string EnsureDecimalPoint(string text) =>
        text.Contains('.') || text.Contains('e') || text.Contains('E')
            ? text
            : text + ".0";

    /// <summary>
    /// Значение неизвестного типа: полное имя типа и инвариантное представление.
    /// </summary>
    private static string FormatUnknown(object value) =>
        $"{value.GetType().FullName}:" +
        $"{Convert.ToString(value, CultureInfo.InvariantCulture)}";
}
