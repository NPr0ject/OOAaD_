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

    private static RuleValue ToValue(RuleValueDto value) => value.Kind.Trim().ToLowerInvariant() switch
    {
        "const" or "constant" or "number" => RuleValue.Const(value.Number
            ?? throw new ArgumentException("Rule value of kind const requires 'number'.")),
        "property" => RuleValue.Property(
            value.Reference ?? throw new ArgumentException("Rule value of kind property requires 'reference'.")),
        "alivecount" => RuleValue.AliveCount(value.Reference),
        "tick" => RuleValue.WorldTick(),
        _ => throw new ArgumentException(
            $"Unknown rule value kind '{value.Kind}': expected const, property, aliveCount or tick.")
    };

    private static RuleComparison ParseComparison(string comparison) => comparison.Trim() switch
    {
        "==" or "=" or "eq" => RuleComparison.Equal,
        "!=" or "ne" => RuleComparison.NotEqual,
        "<" or "lt" => RuleComparison.Less,
        "<=" or "le" => RuleComparison.LessOrEqual,
        ">" or "gt" => RuleComparison.Greater,
        ">=" or "ge" => RuleComparison.GreaterOrEqual,
        _ => throw new ArgumentException(
            $"Unknown comparison '{comparison}': expected ==, !=, <, <=, >, >=.")
    };

    private static RuleSpecMode ParseMode(string mode) => mode.Trim().ToLowerInvariant() switch
    {
        "assert" or "" => RuleSpecMode.Assert,
        "deny" => RuleSpecMode.Deny,
        _ => throw new ArgumentException($"Unknown rule mode '{mode}': expected assert or deny.")
    };
}

/// <summary>Запрос перезапуска игры из snapshot.</summary>
public sealed record RestartRequest(string? GameId = null);
