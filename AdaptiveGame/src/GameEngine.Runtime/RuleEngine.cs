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
    private readonly IReadOnlyList<IGameRule> _rules;

    public RuleEngine(IEnumerable<IGameRule>? rules = null)
    {
        _rules = rules?.ToArray() ?? Array.Empty<IGameRule>();
    }

    public IReadOnlyList<IGameRule> Rules => _rules;

    public void Apply(GameRuleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        foreach (var rule in _rules)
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
