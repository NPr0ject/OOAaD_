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
        if (Arguments is not { } json)
        {
            return true;
        }
        if (json.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in json.EnumerateObject())
        {
            var value = ReadValue(field.Value);
            if (value is null || !values.TryAdd(field.Name, value))
            {
                return false;
            }
        }
        command = command with { Arguments = values };
        return true;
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
            if (axis.Value.ValueKind != JsonValueKind.Number ||
                !axis.Value.TryGetDouble(out var n) || !double.IsFinite(n))
            {
                return null;
            }
            switch (axis.Name)
            {
                case "x" or "X" when x is null: x = n; break;
                case "y" or "Y" when y is null: y = n; break;
                default: return null;
            }
        }
        return x.HasValue && y.HasValue ? new Vector2(x.Value, y.Value) : null;
    }
}
