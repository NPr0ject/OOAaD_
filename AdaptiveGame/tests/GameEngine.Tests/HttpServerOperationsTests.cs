using System.Text.Json;
using GameEngine.Abstractions;
using GameEngine.Http;
using Xunit;

namespace GameEngine.Tests;

/// <summary>
/// Конспект «Остановка и восстановление сервера» + «Конструктор правил»:
/// restart из snapshot продолжает с того же тика; правила добавляются в
/// рантайме и работают на следующих командах.
/// </summary>
public sealed class HttpServerOperationsTests
{
    private const string Source = """
        game "RestartShips"
        team Team1
        object Ship {
            team: Team1
            property Position: Vector2 = (0, 0)
            property Fuel: Number = 100
        }
        command Movement(ship: Ship, delta: Vector2 = (1, 0)) {
            check ship.Fuel > 0
            ship.Position = ship.Position + delta
            ship.Fuel = ship.Fuel - 1
        }
        initial "ship-1": Ship
        capability "Movement" = Movement
        """;

    [Fact]
    public void Restart_continues_from_same_tick()
    {
        var runtime = new GameHttpRuntime("restart", Source);
        runtime.Enqueue(new CommandRequest(
            "Movement",
            new Dictionary<string, JsonElement>
            {
                ["objectId"] = JsonSerializer.SerializeToElement("ship-1"),
                ["delta"] = JsonSerializer.SerializeToElement(new Vector2(3, 0))
            },
            "before-restart"));
        runtime.Tick();

        var before = runtime.State();
        Assert.Equal(1, before.Tick);

        runtime.Restart();

        var after = runtime.State();
        Assert.Equal(before.Tick, after.Tick);
        Assert.Equal(before.Sequence, after.Sequence);
        Assert.Equal(GameStatus.Running, after.Status);

        var ship = Assert.Single(after.Objects);
        Assert.Equal(new Vector2(3, 0), ship.Properties["Position"]);
        Assert.Equal(99d, ship.Properties["Fuel"]);

        // Игра продолжает исполнение после restart.
        runtime.Enqueue(new CommandRequest(
            "Movement",
            new Dictionary<string, JsonElement>
            {
                ["objectId"] = JsonSerializer.SerializeToElement("ship-1"),
                ["delta"] = JsonSerializer.SerializeToElement(new Vector2(1, 1))
            },
            "after-restart"));
        runtime.Tick();

        Assert.Equal(2, runtime.State().Tick);
    }

    [Fact]
    public void Rule_added_at_runtime_applies_to_next_commands()
    {
        var runtime = new GameHttpRuntime("rules", Source);

        var added = runtime.AddRule(new Runtime.RuleSpec(
            "fuel-at-least-10",
            new[]
            {
                new Runtime.RuleConditionSpec(
                    Runtime.RuleValue.Property("Fuel"),
                    Runtime.RuleComparison.GreaterOrEqual,
                    Runtime.RuleValue.Const(10))
            },
            Message: "Fuel dropped below 10."));

        Assert.True(added);

        runtime.Enqueue(new CommandRequest(
            "Movement",
            new Dictionary<string, JsonElement>
            {
                ["objectId"] = JsonSerializer.SerializeToElement("ship-1"),
                ["delta"] = JsonSerializer.SerializeToElement(new Vector2(1, 0))
            },
            "rule-ok-1"));
        Assert.True(runtime.Tick().CommandExecuted);

        // Сжигаем топливо до отказа: правило должно поймать нарушение.
        var failed = 0;
        foreach (var index in Enumerable.Range(0, 95))
        {
            runtime.Enqueue(new CommandRequest(
                "Movement",
                new Dictionary<string, JsonElement>
                {
                    ["objectId"] = JsonSerializer.SerializeToElement("ship-1"),
                    ["delta"] = JsonSerializer.SerializeToElement(new Vector2(1, 0))
                },
                $"rule-burn-{index}"));
            var tick = runtime.Tick();
            if (tick.Error is not null)
            {
                failed++;
                break;
            }
        }

        Assert.Equal(1, failed);
    }

    [Fact]
    public void Duplicate_rule_is_rejected()
    {
        var runtime = new GameHttpRuntime("rules-dup", Source);
        var spec = new Runtime.RuleSpec(
            "same-name",
            new[]
            {
                new Runtime.RuleConditionSpec(
                    Runtime.RuleValue.WorldTick(),
                    Runtime.RuleComparison.GreaterOrEqual,
                    Runtime.RuleValue.Const(0))
            });

        Assert.True(runtime.AddRule(spec));
        Assert.False(runtime.AddRule(spec));
    }

    /// <summary>
    /// Скоупы видны снаружи: дерево root → game scope, у root — системные
    /// регистрации IoC, у игры — capability; карта thread → scope заполнена.
    /// </summary>
    [Fact]
    public void Scopes_endpoint_exposes_tree_and_thread_map()
    {
        var runtime = new GameHttpRuntime("scopes", Source);
        var state = ScopeIntrospection.Describe(runtime.Session.Scope);

        Assert.True(state.Scopes.Count >= 2);
        var root = state.Scopes[0];
        Assert.True(root.IsRoot);
        Assert.Null(root.ParentId);
        Assert.Contains(root.Registrations, r => r.Key == "IoC.Register");

        var game = state.Scopes[^1];
        Assert.False(game.IsRoot);
        Assert.Equal(root.Id, game.ParentId);
        Assert.Contains(game.Registrations, r => r.Key == "Movement");

        Assert.NotEmpty(state.ThreadScopeMap);
    }
}
