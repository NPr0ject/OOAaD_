using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.IoC;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class LeagueTests
{
    private const string Defaults = """
        game "League"
        interface Mobile { property X: Number }
        command Step(u: Mobile) { u.X = u.X + 1 }
        capability "Movement" = Step
        """;

    private const string Match = """
        game "Match"
        team Red
        object A implements Mobile { team: Red property X: Number = 0 }
        object B implements Mobile { team: Red property X: Number = 0 }
        initial "a": A
        initial "b": B

        """;

    private static GameBuildResult Start(MatchLeague league, string extra = "") =>
        league.StartMatch(new DslCompiler(), Match + extra,
            AdapterFactoryBuilder.Create(), new InMemoryGameEventSink());

    private static TickResult Run(GameBuildResult game, string id, string key = "Movement")
    {
        Assert.True(game.Session.Enqueue(key, new Dictionary<string, object?> { ["objectId"] = id }).Accepted);
        return game.Session.Tick();
    }

    [Fact]
    public void Override_is_local_to_one_type_and_match()
    {
        var rules = new LeagueRules(Defaults);
        var league = new MatchLeague(rules);
        var local = Start(league, """
            command Twice(u: A) { Step(u) Step(u) }
            capability "Movement" = Twice
            """);
        var other = Start(league);
        Assert.NotSame(local.Scope, other.Scope);
        Assert.Same(local.Scope.Parent, other.Scope.Parent);
        Assert.Same(GameScopes.Root, local.Scope.Parent!.Parent);
        Assert.Same(rules, other.Scope.Resolve("League.Rules"));
        Assert.Null(Run(local, "a").Error);
        Assert.Null(Run(local, "b").Error);
        Assert.Null(Run(other, "a").Error);
        Assert.Equal(2d, local.World.Find("a")!.Properties["X"]);
        Assert.Equal(1d, local.World.Find("b")!.Properties["X"]);
        Assert.Equal(1d, other.World.Find("a")!.Properties["X"]);
        Assert.Equal(0d, other.World.Find("b")!.Properties["X"]);
    }

    [Theory]
    [InlineData("Movement")]
    [InlineData("Step")]
    public void Denied_alias_or_implementation_cannot_be_called_through_helper(string denied)
    {
        var league = new MatchLeague(new LeagueRules(Defaults, [denied], allowExtensions: true));
        var error = Assert.Throws<DslValidationException>(() => Start(league, """
            command Helper(u: A) { Step(u) }
            command Outer(u: A) { Helper(u) }
            capability "Alias" = Outer
            """));
        Assert.Contains("Outer -> Helper -> Step", error.Message);
        Assert.Contains("forbids", error.Message);
    }

    [Fact]
    public void Denied_alias_cannot_be_replaced_and_nonpublic_keys_never_reach_parent()
    {
        var league = new MatchLeague(new LeagueRules(Defaults, ["Movement"]));
        Assert.Throws<DslValidationException>(() => Start(league, """
            command Replacement(u: A) { u.X = 2 }
            capability "Movement" = Replacement
            """));
        var game = Start(league);
        game.Scope.Parent!.Register("Movement", _ => throw new InvalidOperationException("Parent called"));
        Assert.IsType<CommandRejectedException>(Run(game, "a").Error);
        Assert.IsType<CommandRejectedException>(Run(game, "a", "League.Rules").Error);
        Assert.Equal(0, game.World.Tick);
    }

    [Fact]
    public void Extensions_require_opt_in_and_failures_restore_the_previous_scope()
    {
        const string extra = """
            command Reject(u: A) { check false }
            capability "Extra" = Reject
            """;
        var original = Start(new MatchLeague(new LeagueRules(Defaults)));
        using var guard = GameScopes.Enter(original.Scope);
        Assert.Throws<DslValidationException>(() => Start(new MatchLeague(new LeagueRules(Defaults)), extra));
        Assert.Same(original.Scope, GameScopes.Current);
        var other = Start(new MatchLeague(new LeagueRules(Defaults, allowExtensions: true)), extra);
        Assert.IsType<CommandRejectedException>(Run(other, "a", "Extra").Error);
        Assert.Same(original.Scope, GameScopes.Current);
        Assert.Null(Run(original, "a").Error);
    }

    [Fact]
    public void Reusing_a_public_key_cannot_grant_it_to_a_new_type()
    {
        var defaults = Defaults.Replace("Step(u: Mobile)", "Step(u: A)");
        var league = new MatchLeague(new LeagueRules(defaults));
        var error = Assert.Throws<DslValidationException>(() => Start(league, """
            command Other(u: B) { u.X = 42 }
            capability "Movement" = Other
            """));
        Assert.Contains("for 'B'", error.Message);
    }

    [Fact]
    public void Concrete_target_takes_precedence_over_a_same_named_interface()
    {
        var defaults = Defaults.Replace("Mobile", "A");
        var match = Match.Replace("object A implements Mobile", "object A").Replace("implements Mobile", "implements A") + """
            command Other(u: B) { u.X = 42 }
            capability "Movement" = Other
            """;

        GameBuildResult StartWithExtensions(bool allowExtensions) =>
            new MatchLeague(new LeagueRules(defaults, allowExtensions: allowExtensions))
                .StartMatch(new DslCompiler(), match, AdapterFactoryBuilder.Create(), new InMemoryGameEventSink());

        var error = Assert.Throws<DslValidationException>(() => StartWithExtensions(false));
        Assert.Contains("League does not allow 'Movement' for 'B'", error.Message);

        var game = StartWithExtensions(true);
        Assert.Null(Run(game, "a").Error);
        Assert.Null(Run(game, "b").Error);
        Assert.Equal(1d, game.World.Find("a")!.Properties["X"]);
        Assert.Equal(42d, game.World.Find("b")!.Properties["X"]);
    }

    [Fact]
    public void Changed_league_behavior_changes_the_match_hash()
    {
        var first = Start(new MatchLeague(new LeagueRules(Defaults)));
        var second = Start(new MatchLeague(new LeagueRules(Defaults.Replace("+ 1", "+ 2"))));
        Assert.NotEqual(first.Definition.Hash, second.Definition.Hash);
    }
}
