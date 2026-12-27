using System.Globalization;
using GameEngine.Abstractions;

namespace GameEngine.Runtime;

/// <summary>Вид значения в условии правила.</summary>
public enum RuleValueKind
{
    /// <summary>Константа (<see cref="RuleValue.Number"/>).</summary>
    Constant = 0,

    /// <summary>
    /// Свойство объекта. <see cref="RuleValue.Reference"/> — «objectId.Свойство»
    /// либо просто «Свойство»: тогда берётся целевой объект команды.
    /// </summary>
    ItemProperty = 1,

    /// <summary>Число живых объектов; <see cref="RuleValue.Reference"/> — тип (пусто = все).</summary>
    AliveCount = 2,

    /// <summary>Текущий тик мира.</summary>
    Tick = 3
}

/// <summary>Значение одной стороны условия правила.</summary>
public sealed record RuleValue(RuleValueKind Kind, string? Reference = null, double Number = 0)
{
    public static RuleValue Const(double number) => new(RuleValueKind.Constant, Number: number);

    public static RuleValue Property(string propertyName) =>
        new(RuleValueKind.ItemProperty, Reference: propertyName);

    public static RuleValue PropertyOf(string objectId, string propertyName) =>
        new(RuleValueKind.ItemProperty, Reference: $"{objectId}.{propertyName}");

    public static RuleValue AliveCount(string? objectType = null) =>
        new(RuleValueKind.AliveCount, Reference: objectType);

    public static RuleValue WorldTick() => new(RuleValueKind.Tick);

    internal string Describe() => Kind switch
    {
        RuleValueKind.Constant => Number.ToString(CultureInfo.InvariantCulture),
        RuleValueKind.Tick => "tick",
        RuleValueKind.AliveCount =>
            AliveCountDescriptions[string.IsNullOrWhiteSpace(Reference)](Reference!),
        RuleValueKind.ItemProperty => Reference ?? "property",
        _ => Kind.ToString()
    };

    /// <summary>Счёт живых объектов: без типа — по всем объектам.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string, string>> AliveCountDescriptions =
        new Dictionary<bool, Func<string, string>>
        {
            [true] = _ => "aliveCount",
            [false] = reference => $"aliveCount({reference})",
        };
}

public enum RuleComparison
{
    Equal = 0,
    NotEqual = 1,
    Less = 2,
    LessOrEqual = 3,
    Greater = 4,
    GreaterOrEqual = 5
}

internal static class RuleComparisons
{
    internal sealed record Operation(string Text, Func<double, double, bool> Evaluate);

    private static readonly IReadOnlyDictionary<RuleComparison, Operation> Operations =
        new Dictionary<RuleComparison, Operation>
        {
            [RuleComparison.Equal] = new("==", (left, right) => Math.Abs(left - right) < 1e-9),
            [RuleComparison.NotEqual] = new("!=", (left, right) => Math.Abs(left - right) >= 1e-9),
            [RuleComparison.Less] = new("<", (left, right) => left < right),
            [RuleComparison.LessOrEqual] = new("<=", (left, right) => left <= right),
            [RuleComparison.Greater] = new(">", (left, right) => left > right),
            [RuleComparison.GreaterOrEqual] = new(">=", (left, right) => left >= right)
        };

    internal static Operation? Find(RuleComparison comparison) => Operations.GetValueOrDefault(comparison);
}

/// <summary>Условие «лево — сравнение — право».</summary>
public sealed record RuleConditionSpec(RuleValue Left, RuleComparison Comparison, RuleValue Right)
{
    internal string Describe() => $"{Left.Describe()} {ComparisonText()} {Right.Describe()}";

    private string ComparisonText() =>
        RuleComparisons.Find(Comparison)?.Text ?? Comparison.ToString();
}

/// <summary>
/// Режим правила: <see cref="Assert"/> — все условия обязаны выполняться;
/// <see cref="Deny"/> — ни одно условие не должно выполняться.
/// </summary>
public enum RuleSpecMode
{
    Assert = 0,
    Deny = 1
}

/// <summary>
/// Декларативное описание правила мира: данные, а не код. Собирается
/// <see cref="RuleComposer"/> в <see cref="IGameRule"/> — в том числе во время
/// работы сервера, поэтому набор правил расширяется без правки ядра (OCP).
/// </summary>
public sealed record RuleSpec(
    string Name,
    IReadOnlyList<RuleConditionSpec> Conditions,
    string? Message = null,
    RuleSpecMode Mode = RuleSpecMode.Assert);

/// <summary>Собирает <see cref="IGameRule"/> из <see cref="RuleSpec"/>.</summary>
public static class RuleComposer
{
    public static IGameRule Compose(RuleSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrWhiteSpace(spec.Name);
        ArgumentNullException.ThrowIfNull(spec.Conditions);
        Require.That(
            spec.Conditions.Count > 0,
            () => new ArgumentException($"Rule '{spec.Name}' must declare at least one condition.", nameof(spec)));

        return new DelegateGameRule(spec.Name, context => Evaluate(spec, context));
    }

    public static IReadOnlyList<IGameRule> Compose(params RuleSpec[] specs) =>
        specs.Select(Compose).ToArray();

    private static void Evaluate(RuleSpec spec, GameRuleContext context)
    {
        var results = spec.Conditions
            .Select(condition => EvaluateComparison(condition, context))
            .ToArray();

        // Deny-режим ждёт невыполнения всех условий: ожидание зависит от режима.
        var expected = spec.Mode == RuleSpecMode.Assert;

        // Счёт деталей отложен в фабрику исключения: пока все условия совпадают
        // с ожиданием, описания условий не строятся.
        Require.That(
            results.All(result => result == expected),
            () => new CommandRejectedException(
                spec.Message ??
                $"Rule '{spec.Name}' ({spec.Mode}) failed: {string.Join("; ", Details(spec, results))}."));
    }

    private static IEnumerable<string> Details(RuleSpec spec, bool[] results) =>
        spec.Conditions.Zip(results, (condition, ok) => $"{condition.Describe()} => {ok}");

    private static bool EvaluateComparison(RuleConditionSpec condition, GameRuleContext context)
    {
        var left = Resolve(condition.Left, context);
        var right = Resolve(condition.Right, context);
        var operation = RuleComparisons.Find(condition.Comparison)
            ?? throw new InvalidOperationException($"Unsupported comparison '{condition.Comparison}'.");
        return operation.Evaluate(left, right);
    }

    private static double Resolve(RuleValue value, GameRuleContext context) => value.Kind switch
    {
        RuleValueKind.Constant => value.Number,
        RuleValueKind.Tick => context.State.Tick,
        RuleValueKind.AliveCount => CountAlive(context, value.Reference),
        RuleValueKind.ItemProperty => ReadProperty(context, value.Reference),
        _ => throw new InvalidOperationException($"Unsupported rule value kind '{value.Kind}'.")
    };

    private static double CountAlive(GameRuleContext context, string? objectType) =>
        context.Objects.Alive().Count(item =>
            string.IsNullOrWhiteSpace(objectType) ||
            string.Equals(item.Type, objectType, StringComparison.OrdinalIgnoreCase));

    private static double ReadProperty(GameRuleContext context, string? reference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);

        var (objectId, propertyName) = SplitReference(reference);
        var item = RuleTargets[objectId is null](context, objectId);

        Require.That(
            item.Properties.TryGetValue(propertyName, out var raw),
            () => new CommandRejectedException(
                $"Rule property '{propertyName}' is not defined on object '{item.Id}'."));
        return ToNumber(item, propertyName, raw);
    }

    /// <summary>
    /// Целевой объект свойства: без явного <c>objectId</c> — цель самой команды,
    /// иначе объект по имени (и его отсутствие — отклонение).
    /// </summary>
    private static readonly IReadOnlyDictionary<bool, Func<GameRuleContext, string?, IGameItem>> RuleTargets =
        new Dictionary<bool, Func<GameRuleContext, string?, IGameItem>>
        {
            [true] = (context, _) => TargetOfCommand(context),
            [false] = (context, objectId) => context.Objects.Find(objectId!)
                ?? throw new CommandRejectedException($"Rule target object '{objectId}' was not found."),
        };

    private static IGameItem TargetOfCommand(GameRuleContext context)
    {
        var command = context.Command
            ?? throw new CommandRejectedException(
                "Rule without explicit objectId requires a command with a target object.");

        var target = TargetArguments[
            command.Arguments.TryGetValue("objectId", out _)](command.Arguments);
        return context.RequireItem(target);
    }

    /// <summary>Объявленный <c>objectId</c> приоритетнее первого аргумента команды.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<IReadOnlyDictionary<string, object?>, object?>> TargetArguments =
        new Dictionary<bool, Func<IReadOnlyDictionary<string, object?>, object?>>
        {
            [true] = arguments => arguments["objectId"],
            [false] = arguments => arguments.Values.FirstOrDefault(),
        };

    private static (string? ObjectId, string PropertyName) SplitReference(string reference)
    {
        var separator = reference.IndexOf('.');
        return ReferenceParts[separator > 0](reference, separator);
    }

    /// <summary>«<c>objectId.Свойство</c>» либо просто «Свойство».</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string, int, (string? ObjectId, string PropertyName)>> ReferenceParts =
        new Dictionary<bool, Func<string, int, (string? ObjectId, string PropertyName)>>
        {
            [true] = (reference, separator) =>
                (reference[..separator], reference[(separator + 1)..]),
            [false] = (reference, _) => (null, reference),
        };

    private static double ToNumber(IGameItem item, string propertyName, object? value) => value switch
    {
        double number => number,
        float number => number,
        int number => number,
        long number => number,
        decimal number => (double)number,
        short number => number,
        byte number => number,
        Vector2 vector => vector.Length,
        string text when double.TryParse(text, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => throw new CommandRejectedException(
            $"Property '{propertyName}' of object '{item.Id}' has non-numeric value '{value}'.")
    };
}

/// <summary>
/// Текучий конструктор правил: собирает <see cref="RuleSpec"/> и превращает его
/// в <see cref="IGameRule"/> без написания класса правила.
/// </summary>
public sealed class RuleBuilder
{
    private readonly string _name;
    private readonly List<RuleConditionSpec> _conditions = new();
    private string? _message;
    private RuleSpecMode _mode = RuleSpecMode.Assert;

    private RuleBuilder(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _name = name;
    }

    public static RuleBuilder Named(string name) => new(name);

    /// <summary>Условие на свойстве целевого объекта команды.</summary>
    public RuleOperandSubject Property(string propertyName) =>
        new(this, RuleValue.Property(propertyName));

    /// <summary>Условие на свойстве конкретного объекта.</summary>
    public RuleOperandSubject PropertyOf(string objectId, string propertyName) =>
        new(this, RuleValue.PropertyOf(objectId, propertyName));

    /// <summary>Условие на числе живых объектов (можно по типу).</summary>
    public RuleOperandSubject AliveCount(string? objectType = null) =>
        new(this, RuleValue.AliveCount(objectType));

    /// <summary>Условие на текущем тике мира.</summary>
    public RuleOperandSubject Tick() => new(this, RuleValue.WorldTick());

    /// <summary>Инвертирует смысл: условия не должны выполняться.</summary>
    public RuleBuilder Deny()
    {
        _mode = RuleSpecMode.Deny;
        return this;
    }

    public RuleBuilder Message(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        _message = message;
        return this;
    }

    internal RuleBuilder Append(RuleValue left, RuleComparison comparison, RuleValue right)
    {
        _conditions.Add(new RuleConditionSpec(left, comparison, right));
        return this;
    }

    public RuleSpec ToSpec() =>
        new(_name, _conditions.ToArray(), _message, _mode);

    public IGameRule Build() => RuleComposer.Compose(ToSpec());
}

/// <summary>Левая часть условия: выбирает операцию сравнения и завершает условие.</summary>
public sealed class RuleOperandSubject
{
    private readonly RuleBuilder _owner;
    private readonly RuleValue _left;

    internal RuleOperandSubject(RuleBuilder owner, RuleValue left)
    {
        _owner = owner;
        _left = left;
    }

    public RuleBuilder EqualTo(double value) => Append(RuleComparison.Equal, value);

    public RuleBuilder NotEqualTo(double value) => Append(RuleComparison.NotEqual, value);

    public RuleBuilder LessThan(double value) => Append(RuleComparison.Less, value);

    public RuleBuilder AtMost(double value) => Append(RuleComparison.LessOrEqual, value);

    public RuleBuilder GreaterThan(double value) => Append(RuleComparison.Greater, value);

    public RuleBuilder AtLeast(double value) => Append(RuleComparison.GreaterOrEqual, value);

    public RuleBuilder ComparedTo(RuleComparison comparison, RuleValue right) =>
        _owner.Append(_left, comparison, right);

    private RuleBuilder Append(RuleComparison comparison, double value) =>
        _owner.Append(_left, comparison, RuleValue.Const(value));
}
