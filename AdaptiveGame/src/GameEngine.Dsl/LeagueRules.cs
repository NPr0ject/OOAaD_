using System.Collections.Frozen;
using System.Text.Json;

namespace GameEngine.Dsl;

/// <summary>Общие объявления лиги без мира, объектов и фабрик конкретной игры.</summary>
public sealed class LeagueRules
{
    private readonly DslGame _defaults;
    private readonly bool _allowExtensions;
    internal FrozenSet<string> Denied { get; }
    internal string FingerprintInput { get; }

    public LeagueRules(string source, IEnumerable<string>? denied = null, bool allowExtensions = false)
    {
        _defaults = new DslParser(new DslLexer(source).Tokenize()).Parse();
        if (_defaults.Teams.Count + _defaults.Objects.Count + _defaults.InitialObjects.Count > 0)
        {
            throw new DslValidationException("Teams, objects and initial state belong to the match.");
        }

        _allowExtensions = allowExtensions;
        var blocked = new HashSet<string>(denied ?? [], StringComparer.Ordinal);
        foreach (var group in _defaults.Capabilities.GroupBy(c => c.Key, StringComparer.Ordinal))
        {
            if (group.Count() > 1)
            {
                throw new DslValidationException($"Duplicate league capability '{group.Key}'.", group.Last().Line);
            }
        }

        // Запрет публичного алиаса распространяется на его реализацию.
        var implementations = _defaults.Capabilities.Where(c => blocked.Contains(c.Key))
            .Select(c => c.CommandName).ToArray();
        blocked.UnionWith(implementations);
        Denied = blocked.ToFrozenSet(StringComparer.Ordinal);
        FingerprintInput = JsonSerializer.Serialize(new { source, allowExtensions, denied = Denied.Order(StringComparer.Ordinal) });
    }

    internal DslGame Apply(DslGame match)
    {
        foreach (var action in match.Capabilities)
        {
            if (Denied.Contains(action.Key) || Denied.Contains(action.CommandName))
            {
                throw new DslValidationException(
                    $"League forbids '{action.Key}' -> '{action.CommandName}'.", action.Line);
            }

            if (!_allowExtensions)
            {
                var parent = _defaults.Capabilities.FirstOrDefault(c => c.Key == action.Key);
                if (parent is null)
                {
                    throw new DslValidationException($"League does not allow new capability '{action.Key}'.", action.Line);
                }

                var commands = _defaults.Commands.Concat(match.Commands);
                string? Target(DslCapability capability) => capability.PolicyTarget ??
                    commands.FirstOrDefault(c => c.Name == capability.CommandName)?.Parameters.FirstOrDefault()?.TypeName;
                var inheritedType = Target(parent);
                var localType = Target(action);
                if (inheritedType is not null && localType is not null)
                {
                    var inheritedTargets = DslCompiler.ResolveTargetTypes(inheritedType, match.Objects);
                    var localTargets = DslCompiler.ResolveTargetTypes(localType, match.Objects);
                    var extra = localTargets.Except(inheritedTargets, StringComparer.Ordinal).FirstOrDefault();
                    if (extra is not null)
                    {
                        throw new DslValidationException(
                            $"League does not allow '{action.Key}' for '{extra}'.", action.Line);
                    }
                }
            }
        }

        var inherited = _defaults.Capabilities
            .Where(c => !Denied.Contains(c.Key) && !Denied.Contains(c.CommandName));
        return new DslGame(match.Name, match.Teams,
            _defaults.Interfaces.Concat(match.Interfaces).ToArray(), match.Objects,
            _defaults.Commands.Concat(match.Commands).ToArray(),
            inherited.Concat(match.Capabilities).ToArray(), match.InitialObjects);
    }
}
