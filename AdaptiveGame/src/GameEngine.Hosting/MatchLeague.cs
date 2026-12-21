using GameEngine.Abstractions;
using GameEngine.Dsl;
using GameEngine.IoC;
using GameEngine.Runtime;

namespace GameEngine.Hosting;

/// <summary>Область лиги содержит только правила. Исполнители создаются для мира матча.</summary>
public sealed class MatchLeague
{
    private const string RulesKey = "League.Rules";
    private readonly IScope _scope;

    public MatchLeague(LeagueRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        _scope = GameScopes.New(GameScopes.Root);
        _scope.Register(RulesKey, _ => rules);
    }

    public GameBuildResult StartMatch(
        DslCompiler compiler, string source, IAdapterFactory adapters, IGameEventSink events)
    {
        var rules = (LeagueRules)_scope.Resolve(RulesKey);
        var game = compiler.Compile(source, rules);
        return new GameBuilder(game.Definition.Id, adapters, events, parentScope: _scope)
            .WithCompiledGame(game)
            .WithAtomicSteps()
            .BuildAndStart();
    }
}
