using System.Text.Json;
using System.Text.Json.Serialization;
using GameEngine.Abstractions;
using GameEngine.Server;

namespace GameEngine.Http;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MatchRequest(string Key, string ObjectId, string IdempotencyKey, JsonElement? Arguments){
    public bool TryRead(out MatchCommand command)
    {
        command = new MatchCommand(Key, ObjectId, IdempotencyKey);
        // Разбор возвращает и валидность, и собранную команду: аргументы
        // попадают в out-параметр только через возвращаемое значение.
        (command, var valid) = ArgumentReaders[Arguments is { ValueKind: JsonValueKind.Object }](command, Arguments);
        return valid;
    }

    /// <summary>Разбор аргументов: отсутствие аргументов — валидная команда без
    /// аргументов; не-объект — ошибка разбора.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<MatchCommand, JsonElement?, (MatchCommand, bool)>>
        ArgumentReaders = new Dictionary<bool, Func<MatchCommand, JsonElement?, (MatchCommand, bool)>>
        {
            [true] = ReadArguments,
            [false] = (command, arguments) => (command, arguments is null),
        };

    private static (MatchCommand, bool) ReadArguments(MatchCommand command, JsonElement? arguments)
    {
        var fields = arguments!.Value.EnumerateObject()
            .Select(field => (Name: field.Name, Value: ReadValue(field.Value)))
            .ToArray();
        var valid = fields.All(pair => pair.Value is not null) &&
                    fields.Select(pair => pair.Name).Distinct(StringComparer.Ordinal).Count() == fields.Length;
        return (Builders[valid](command, fields), valid);
    }

    /// <summary>Сборка команды: валидные поля — команда с аргументами, иначе — без.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<MatchCommand, (string Name, object? Value)[], MatchCommand>>
        Builders = new Dictionary<bool, Func<MatchCommand, (string Name, object? Value)[], MatchCommand>>
        {
            [true] = (command, fields) => command with
            {
                Arguments = fields.ToDictionary(pair => pair.Name, pair => pair.Value, StringComparer.Ordinal)
            },
            [false] = (command, _) => command,
        };

    private static object? ReadValue(JsonElement value) => ValueReaders[value.ValueKind](value);

    /// <summary>Чтение значения аргумента по виду JSON-значения; прочие виды — null.</summary>
    private static readonly IReadOnlyDictionary<JsonValueKind, Func<JsonElement, object?>> ValueReaders =
        new Dictionary<JsonValueKind, Func<JsonElement, object?>>
        {
            [JsonValueKind.String] = value => value.GetString(),
            [JsonValueKind.True] = value => value.GetBoolean(),
            [JsonValueKind.False] = value => value.GetBoolean(),
            [JsonValueKind.Number] = ReadNumberValue,
            [JsonValueKind.Object] = value => ReadVector(value),
            [JsonValueKind.Null] = _ => null,
            [JsonValueKind.Undefined] = _ => null,
            [JsonValueKind.Array] = _ => null,
        };

    private static object? ReadNumberValue(JsonElement value) =>
        NumberValues[value.TryGetDouble(out var number) && double.IsFinite(number)](value, number);

    /// <summary>Число: конечное — double; нечисловое или бесконечное — ошибка разбора (null).</summary>
    private static readonly IReadOnlyDictionary<bool, Func<JsonElement, double, object?>> NumberValues =
        new Dictionary<bool, Func<JsonElement, double, object?>>
        {
            [true] = (_, number) => number,
            [false] = (_, _) => null,
        };

    private static Vector2? ReadVector(JsonElement value)
    {
        var axes = value.EnumerateObject()
            .Select(axis => (Slot: AxisSlots.GetValueOrDefault(axis.Name, UnknownSlot),
                Number: AxisNumbers.GetValueOrDefault(axis.Name, UnknownAxis)(axis.Value)))
            .ToArray();
        var valid = axes.Length == 2 &&
                    axes.All(axis => axis.Slot != UnknownSlot && axis.Number is not null) &&
                    axes.Select(axis => axis.Slot).Distinct().Count() == axes.Length;
        return VectorResults[valid](axes);
    }

    private const int UnknownSlot = -1;

    /// <summary>Оси вектора: имя оси — слот (0 — x, 1 — y); неизвестное имя — ошибка разбора.</summary>
    private static readonly IReadOnlyDictionary<string, int> AxisSlots =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["x"] = 0,
            ["X"] = 0,
            ["y"] = 1,
            ["Y"] = 1,
        };

    /// <summary>Значение оси: конечное число; нечисловое — null (ошибка разбора).</summary>
    private static readonly IReadOnlyDictionary<string, Func<JsonElement, double?>> AxisNumbers =
        new Dictionary<string, Func<JsonElement, double?>>(StringComparer.Ordinal)
        {
            ["x"] = ReadAxisNumber,
            ["X"] = ReadAxisNumber,
            ["y"] = ReadAxisNumber,
            ["Y"] = ReadAxisNumber,
        };

    private static double? ReadAxisNumber(JsonElement value)
    {
        // TryGetDouble бросает для не-числового элемента: сначала проверяем вид
        // значения. number объявлен заранее: при не-числе используется значение 0.
        double number = 0;
        var valid = value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out number) && double.IsFinite(number);
        return AxisValues[valid](value, number);
    }

    /// <summary>Значение оси: конечное число — double, иначе — null.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<JsonElement, double, double?>> AxisValues =
        new Dictionary<bool, Func<JsonElement, double, double?>>
        {
            [true] = (_, number) => number,
            [false] = (_, _) => null,
        };

    private static double? UnknownAxis(JsonElement _) => null;

    /// <summary>Вектор: каждая ось входит ровно один раз с конечным числом; иначе — null.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<(int Slot, double? Number)[], Vector2?>> VectorResults =
        new Dictionary<bool, Func<(int Slot, double? Number)[], Vector2?>>
        {
            [true] = axes => new Vector2(
                axes.First(axis => axis.Slot == 0).Number!.Value,
                axes.First(axis => axis.Slot == 1).Number!.Value),
            [false] = _ => null,
        };
}
