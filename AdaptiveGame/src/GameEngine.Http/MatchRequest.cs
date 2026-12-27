using System.Text.Json;
using System.Text.Json.Serialization;
using GameEngine.Abstractions;
using GameEngine.Server;

namespace GameEngine.Http;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MatchRequest(string Key, string ObjectId, string IdempotencyKey, JsonElement? Arguments)
{
    public bool TryRead(out MatchCommand command)
    {
        command = new MatchCommand(Key, ObjectId, IdempotencyKey);
        if (Arguments is not { ValueKind: JsonValueKind.Object } json)
        {
            // Отсутствие аргументов — валидная команда без аргументов; не-объект — ошибка разбора.
            return Arguments is null;
        }

        var fields = json.EnumerateObject()
            .Select(field => (Name: field.Name, Value: ReadValue(field.Value)))
            .ToArray();
        var valid = fields.All(pair => pair.Value is not null) &&
                    fields.Select(pair => pair.Name).Distinct(StringComparer.Ordinal).Count() == fields.Length;
        command = valid
            ? command with
            {
                Arguments = fields.ToDictionary(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal)
            }
            : command;
        return valid;
    }

    private static object? ReadValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
        JsonValueKind.Number when value.TryGetDouble(out var number) && double.IsFinite(number) => number,
        JsonValueKind.Object => ReadVector(value),
        _ => null
    };

    private static Vector2? ReadVector(JsonElement value)
    {
        double? x = null, y = null;
        foreach (var axis in value.EnumerateObject())
        {
            switch (axis.Name)
            {
                case "x" or "X" when IsFiniteNumber(axis.Value, out var xNumber) && x is null:
                    x = xNumber;
                    break;
                case "y" or "Y" when IsFiniteNumber(axis.Value, out var yNumber) && y is null:
                    y = yNumber;
                    break;
                default:
                    // Нечисловое значение, повторное имя оси или неизвестное имя — ошибка разбора.
                    return null;
            }
        }

        return x.HasValue && y.HasValue ? new Vector2(x.Value, y.Value) : null;
    }

    private static bool IsFiniteNumber(JsonElement value, out double number)
    {
        number = default;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number) && double.IsFinite(number);
    }
}
