using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameEngine.Abstractions;

namespace GameEngine.Serialization;

public static class SnapshotJson
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true
        };

        options.Converters.Add(new ObjectValueJsonConverter());
        return options;
    }
}

/// <summary>
/// Сохраняет object-значения свойств и аргументов команд без потери Vector2.
/// Примитивы пишутся как JSON-примитивы, Vector2 — с маркером "$type".
/// </summary>
public sealed class ObjectValueJsonConverter : JsonConverter<object?>
{
    public override object? Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        return FromElement(document.RootElement);
    }

    public override void Write(
        Utf8JsonWriter writer,
        object? value,
        JsonSerializerOptions options) =>
        WriteValue(writer, value, options);

    public static object? FromElement(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.Array => element.EnumerateArray()
                .Select(FromElement)
                .ToList(),
            JsonValueKind.Object => FromObject(element),
            _ => element.GetRawText()
        };
    }

    private static object? FromObject(JsonElement element)
    {
        if (element.TryGetProperty("$type", out var type))
        {
            var marker = type.GetString();
            if (string.Equals(marker, "Vector2", StringComparison.Ordinal))
            {
                return new Vector2(
                    element.GetProperty("x").GetDouble(),
                    element.GetProperty("y").GetDouble());
            }

            if (string.Equals(marker, "Angle", StringComparison.Ordinal))
            {
                return new Angle(
                    element.GetProperty("k").GetInt32(),
                    element.GetProperty("n").GetInt32());
            }

            if (string.Equals(marker, "GameItemRef", StringComparison.Ordinal) &&
                element.TryGetProperty("id", out var id))
            {
                return id.GetString();
            }
        }

        var dictionary = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            dictionary[property.Name] = FromElement(property.Value);
        }

        return dictionary;
    }

    private static void WriteValue(
        Utf8JsonWriter writer,
        object? value,
        JsonSerializerOptions options)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                return;
            case IGameItem item:
                writer.WriteStartObject();
                writer.WriteString("$type", "GameItemRef");
                writer.WriteString("id", item.Id);
                writer.WriteEndObject();
                return;
            case Vector2 vector:
                writer.WriteStartObject();
                writer.WriteString("$type", "Vector2");
                writer.WriteNumber("x", vector.X);
                writer.WriteNumber("y", vector.Y);
                writer.WriteEndObject();
                return;
            case Angle angle:
                writer.WriteStartObject();
                writer.WriteString("$type", "Angle");
                writer.WriteNumber("k", angle.Numerator);
                writer.WriteNumber("n", angle.Denominator);
                writer.WriteEndObject();
                return;
            case string text:
                writer.WriteStringValue(text);
                return;
            case bool boolean:
                writer.WriteBooleanValue(boolean);
                return;
            case double number:
                writer.WriteNumberValue(number);
                return;
            case float number:
                writer.WriteNumberValue(number);
                return;
            case int number:
                writer.WriteNumberValue(number);
                return;
            case long number:
                writer.WriteNumberValue(number);
                return;
            case decimal number:
                writer.WriteNumberValue(number);
                return;
            case IReadOnlyDictionary<string, object?> readOnlyDictionary:
                WriteDictionary(writer, readOnlyDictionary, options);
                return;
            case IDictionary dictionary:
                WriteDictionary(writer, dictionary, options);
                return;
            case IEnumerable enumerable:
                writer.WriteStartArray();
                foreach (var item in enumerable)
                {
                    WriteValue(writer, item, options);
                }

                writer.WriteEndArray();
                return;
            default:
                JsonSerializer.Serialize(writer, value, value.GetType(), options);
                return;
        }
    }

    private static void WriteDictionary(
        Utf8JsonWriter writer,
        IEnumerable<KeyValuePair<string, object?>> dictionary,
        JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var pair in dictionary)
        {
            writer.WritePropertyName(pair.Key);
            WriteValue(writer, pair.Value, options);
        }

        writer.WriteEndObject();
    }

    private static void WriteDictionary(
        Utf8JsonWriter writer,
        IDictionary dictionary,
        JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (DictionaryEntry entry in dictionary)
        {
            writer.WritePropertyName(Convert.ToString(entry.Key) ?? string.Empty);
            WriteValue(writer, entry.Value, options);
        }

        writer.WriteEndObject();
    }
}
