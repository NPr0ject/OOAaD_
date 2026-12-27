using System.Text.Json;
using GameEngine.Runtime;

namespace GameEngine.Http;

/// <summary>DTO условия конструктора правил (HTTP-запрос).</summary>
public sealed record RuleConditionDto(
    RuleValueDto Left,
    string Comparison,
    RuleValueDto Right);

/// <summary>DTO значения условия: константа / свойство / aliveCount / tick.</summary>
public sealed record RuleValueDto(
    string Kind,
    string? Reference = null,
    double? Number = null);

/// <summary>
/// DTO правила конструктора: имя, список условий, режим (assert/deny) и
/// сообщение об отказе. Превращается в <see cref="RuleSpec"/> и регистрируется
/// в работающей сессии без правки кода (конструктор правил, стр. 26–32/43–52).
/// </summary>
public sealed record RuleSpecDto(
    string Name,
    IReadOnlyList<RuleConditionDto> Conditions,
    string? Message = null,
    string Mode = "assert")
{
    public RuleSpec ToSpec() =>
        new(
            Name,
            Conditions.Select(ToCondition).ToArray(),
            Message,
            ParseMode(Mode));

    private static RuleConditionSpec ToCondition(RuleConditionDto condition) =>
        new(ToValue(condition.Left), ParseComparison(condition.Comparison), ToValue(condition.Right));

    private static RuleValue ToValue(RuleValueDto value) =>
        ValueKindParsers.GetValueOrDefault(value.Kind.Trim().ToLowerInvariant(), UnknownValueKind)(value);

    /// <summary>Разбор значения правила по kind: const — из number, property — из reference,
    /// aliveCount — ссылка на объект, tick — тик мира; неизвестный kind — ArgumentException.</summary>
    private static readonly IReadOnlyDictionary<string, Func<RuleValueDto, RuleValue>> ValueKindParsers =
        new Dictionary<string, Func<RuleValueDto, RuleValue>>(StringComparer.Ordinal)
        {
            ["const"] = ConstValue,
            ["constant"] = ConstValue,
            ["number"] = ConstValue,
            ["property"] = value => RuleValue.Property(
                value.Reference ?? throw new ArgumentException("Rule value of kind property requires 'reference'.")),
            ["alivecount"] = value => RuleValue.AliveCount(value.Reference),
            ["tick"] = _ => RuleValue.WorldTick(),
        };

    private static RuleValue ConstValue(RuleValueDto value) =>
        RuleValue.Const(value.Number
            ?? throw new ArgumentException("Rule value of kind const requires 'number'."));

    private static RuleValue UnknownValueKind(RuleValueDto value) =>
        throw new ArgumentException(
            $"Unknown rule value kind '{value.Kind}': expected const, property, aliveCount or tick.");

    private static RuleComparison ParseComparison(string comparison)
    {
        var normalized = comparison.Trim();
        return ComparisonParsers.GetValueOrDefault(normalized, _ => UnknownComparison(comparison))(normalized);
    }

    /// <summary>Разбор операции сравнения: две записи на операцию (символ и мнемоника).</summary>
    private static readonly IReadOnlyDictionary<string, Func<string, RuleComparison>> ComparisonParsers =
        new Dictionary<string, Func<string, RuleComparison>>(StringComparer.Ordinal)
        {
            ["=="] = _ => RuleComparison.Equal,
            ["="] = _ => RuleComparison.Equal,
            ["eq"] = _ => RuleComparison.Equal,
            ["!="] = _ => RuleComparison.NotEqual,
            ["ne"] = _ => RuleComparison.NotEqual,
            ["<"] = _ => RuleComparison.Less,
            ["lt"] = _ => RuleComparison.Less,
            ["<="] = _ => RuleComparison.LessOrEqual,
            ["le"] = _ => RuleComparison.LessOrEqual,
            [">"] = _ => RuleComparison.Greater,
            ["gt"] = _ => RuleComparison.Greater,
            [">="] = _ => RuleComparison.GreaterOrEqual,
            ["ge"] = _ => RuleComparison.GreaterOrEqual,
        };

    private static RuleComparison UnknownComparison(string comparison) =>
        throw new ArgumentException(
            $"Unknown comparison '{comparison}': expected ==, !=, <, <=, >, >=.");

    private static RuleSpecMode ParseMode(string mode)
    {
        var normalized = mode.Trim().ToLowerInvariant();
        return ModeParsers.GetValueOrDefault(normalized, _ => UnknownMode(mode))(normalized);
    }

    /// <summary>Разбор режима правила: пустая строка — как assert.</summary>
    private static readonly IReadOnlyDictionary<string, Func<string, RuleSpecMode>> ModeParsers =
        new Dictionary<string, Func<string, RuleSpecMode>>(StringComparer.Ordinal)
        {
            ["assert"] = _ => RuleSpecMode.Assert,
            [""] = _ => RuleSpecMode.Assert,
            ["deny"] = _ => RuleSpecMode.Deny,
        };

    private static RuleSpecMode UnknownMode(string mode) =>
        throw new ArgumentException($"Unknown rule mode '{mode}': expected assert or deny.");
}

/// <summary>Запрос перезапуска игры из snapshot.</summary>
public sealed record RestartRequest(string? GameId = null);
