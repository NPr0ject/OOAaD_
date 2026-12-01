using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Runtime;
using Xunit;

namespace GameEngine.Tests;

public sealed class RuleEngineTests
{
    private const string Dsl = """
        game "rules"
        team Team1
        object Ship {
            team: Team1
            property Position: Vector2 = (0, 0)
        }
        command Movement(ship: Ship, delta: Vector2 = (1, 0)) {
            ship.Position = ship.Position + delta
        }
        initial "ship-1": Ship
        capability "Movement" = Movement
        """;

    private static GameBuildResult Build(params IGameRule[] rules)
    {
        var compiled = new DslCompiler().Compile(Dsl);
        var builder = new GameBuilder(
                "rules",
                AdapterFactoryBuilder.Create(),
                new InMemoryGameEventSink())
            .WithCompiledGame(compiled);

        foreach (var rule in rules)
        {
            builder.WithRule(rule);
        }

        return builder.BuildAndStart();
    }

    [Fact]
    public void Rules_run_after_command_and_before_tick_increment()
    {
        var observed = new List<string>();
        var game = Build(new DelegateGameRule(
            "observe",
            context => observed.Add(
                $"tick={context.State.Tick};" +
                $"command={context.Command?.CommandKey};" +
                $"position={context.RequireItem(context.Command!.Arguments["objectId"]).Properties["Position"]}")));

        game.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?> { ["objectId"] = "ship-1" });
        var result = game.Session.Tick();

        Assert.Null(result.Error);
        Assert.Single(observed);
        Assert.Equal("tick=0;command=Movement;position=(1, 0)", observed[0]);
        Assert.Equal(1, game.World.Tick);
    }

    [Fact]
    public void Rule_failure_is_reported_and_does_not_increment_tick()
    {
        var game = Build(new DelegateGameRule(
            "boom",
            _ => throw new InvalidOperationException("rule failed")));

        game.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?> { ["objectId"] = "ship-1" });
        var result = game.Session.Tick();

        Assert.NotNull(result.Error);
        Assert.IsType<GameRuleException>(result.Error);
        Assert.Equal(0, game.World.Tick);
        Assert.True(((InMemoryGameEventSink)game.Session.Events).Contains("RuleFailed"));
        Assert.Equal(
            new Vector2(1, 0),
            game.World.Find("ship-1")!.Properties["Position"]);
    }

    /// <summary>
    /// Находка №10 (docs/reviewer-report.md §4.10): одна команда не может быть
    /// посчитана одновременно и исполненной, и ошибочной. Ошибка правила
    /// увеличивает только <c>CommandsFailed</c>.
    /// </summary>
    [Fact]
    public void Rule_failure_counts_command_as_failed_only_never_as_executed()
    {
        var game = Build(new DelegateGameRule(
            "boom",
            _ => throw new InvalidOperationException("rule failed")));

        game.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?> { ["objectId"] = "ship-1" });

        Assert.IsType<GameRuleException>(game.Session.Tick().Error);

        Assert.Equal(1, game.Session.Metrics.CommandsFailed);
        Assert.Equal(0, game.Session.Metrics.CommandsExecuted);
        Assert.Equal(0, game.Session.Metrics.Ticks);
    }

    /// <summary>
    /// Обратная сторона той же семантики: доведённая до конца команда с
    /// успешными правилами учитывается ровно один раз — как исполненная.
    /// </summary>
    [Fact]
    public void Successful_tick_counts_command_as_executed_only()
    {
        var game = Build();

        game.Session.Enqueue(
            "Movement",
            new Dictionary<string, object?> { ["objectId"] = "ship-1" });

        Assert.Null(game.Session.Tick().Error);

        Assert.Equal(1, game.Session.Metrics.CommandsExecuted);
        Assert.Equal(0, game.Session.Metrics.CommandsFailed);
        Assert.Equal(1, game.Session.Metrics.Ticks);
    }
}
