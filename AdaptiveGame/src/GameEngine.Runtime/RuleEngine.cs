using GameEngine.Abstractions;

namespace GameEngine.Runtime;

public sealed class GameRuleException : Exception
{
    public GameRuleException(string ruleName, Exception innerException)
        : base($"Rule '{ruleName}' failed: {innerException.Message}", innerException)
    {
        RuleName = ruleName;
    }

    public string RuleName { get; }
}

/// <summary>Детерминированный набор правил, применяемых после каждой команды.</summary>
public sealed class RuleEngine
{
    private readonly object _sync = new();
    private readonly List<IGameRule> _rules;

    public RuleEngine(IEnumerable<IGameRule>? rules = null)
    {
        _rules = rules?.ToList() ?? new List<IGameRule>();
    }

    /// <summary>Текущие правила: snapshot без блокировки на время чтения.</summary>
    public IReadOnlyList<IGameRule> Rules
    {
        get
        {
            lock (_sync)
            {
                return _rules.ToArray();
            }
        }
    }

    /// <summary>
    /// Добавляет правило во время работы (конструктор правил: правила собираются
    /// в рантайме без правки кода). Возвращает false, если правило с таким именем
    /// уже есть.
    /// </summary>
    public bool Add(IGameRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        lock (_sync)
        {
            // Проверка имени и вставка — под одним замком: && вычисляется слева
            // направо, поэтому правило добавляется только при уникальном имени.
            return IsUniqueName(rule) && AddNewRule(rule);
        }
    }

    private bool IsUniqueName(IGameRule rule) =>
        !_rules.Any(existing =>
            string.Equals(existing.Name, rule.Name, StringComparison.Ordinal));

    private bool AddNewRule(IGameRule rule)
    {
        _rules.Add(rule);
        return true;
    }

    public void Apply(GameRuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Snapshot правил: правило, добавленное во время Apply, применится со
        // следующей команды — без гонок по списку.
        foreach (var rule in Rules)
        {
            try
            {
                rule.Apply(context);
            }
            catch (Exception exception)
            {
                throw new GameRuleException(rule.Name, exception);
            }
        }
    }
}
