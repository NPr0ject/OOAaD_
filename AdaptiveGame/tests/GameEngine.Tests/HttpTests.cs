using System.Text.Json;
using GameEngine.Abstractions;
using GameEngine.Http;
using Xunit;

namespace GameEngine.Tests;

public sealed class HttpTests
{
    private const string Source = """
        game "HttpShips"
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
    public void Runtime_accepts_http_style_command_and_advances_tick()
    {
        var runtime = new GameHttpRuntime("http-ships", Source);
        var request = new CommandRequest(
            "Movement",
            new Dictionary<string, JsonElement>
            {
                ["objectId"] = JsonSerializer.SerializeToElement("ship-1"),
                ["delta"] = JsonSerializer.SerializeToElement(new Vector2(2, 1))
            },
            "http-command-1");

        var enqueued = runtime.Enqueue(request);
        Assert.True(enqueued.Accepted);
        Assert.True(runtime.Tick().CommandExecuted);

        var state = runtime.State();
        Assert.Equal(GameStatus.Running, state.Status);
        Assert.Equal(1, state.Tick);
        var ship = Assert.Single(state.Objects);
        Assert.Equal(new Vector2(2, 1), ship.Properties["Position"]);
        Assert.Equal(99d, ship.Properties["Fuel"]);
    }

    /// <summary>
    /// Порядок ключей JSON семантически незначим: аргументы связываются по
    /// объявленным именам параметров команды (objectId, delta), поэтому обратный
    /// порядок ключей даёт тот же результат, что и прямой, и tick растёт.
    /// </summary>
    [Fact]
    public void Command_result_does_not_depend_on_json_key_order()
    {
        var forward = RunMovement(reversed: false);
        var backward = RunMovement(reversed: true);

        var forwardShip = Assert.Single(forward.Objects);
        var backwardShip = Assert.Single(backward.Objects);

        Assert.Equal(1, forward.Tick);
        Assert.Equal(1, backward.Tick);
        Assert.Equal(forwardShip.Properties["Position"], backwardShip.Properties["Position"]);
        Assert.Equal(new Vector2(2, 1), backwardShip.Properties["Position"]);
        Assert.Equal(99d, backwardShip.Properties["Fuel"]);
    }

    [Fact]
    public void Json_arguments_support_scalars_vectors_arrays_and_nulls()
    {
        using var document = JsonDocument.Parse("""
            {
              "delta": { "x": 3, "y": 4 },
              "count": 2,
              "flag": true,
              "name": "ship",
              "missing": null,
              "items": [1, "two"]
            }
            """);

        var arguments = GameHttpRuntime.FromArguments(
            document.RootElement.EnumerateObject()
                .ToDictionary(property => property.Name, property => property.Value.Clone()));

        Assert.Equal(new Vector2(3, 4), arguments["delta"]);
        Assert.Equal(2, arguments["count"]);
        Assert.Equal(true, arguments["flag"]);
        Assert.Equal("ship", arguments["name"]);
        Assert.Null(arguments["missing"]);
        var items = Assert.IsType<object?[]>(arguments["items"]);
        Assert.Equal(new object?[] { 1, "two" }, items);
    }

    [Fact]
    public void Runtime_pause_resume_stop_and_snapshot_are_exposed()
    {
        var runtime = new GameHttpRuntime("http-ships", Source);

        runtime.Pause();
        Assert.Equal(GameStatus.Paused, runtime.State().Status);

        runtime.Resume();
        Assert.Equal(GameStatus.Running, runtime.State().Status);

        var snapshot = runtime.SnapshotJson();
        Assert.Contains("\"formatVersion\"", snapshot);
        Assert.Contains("\"gameDefinitionHash\"", snapshot);

        runtime.Stop();
        Assert.Equal(GameStatus.Stopped, runtime.State().Status);
    }

    /// <summary>
    /// Одна и та же команда Movement: меняется только порядок ключей JSON.
    /// </summary>
    private static GameHttpState RunMovement(bool reversed)
    {
        var runtime = new GameHttpRuntime("http-ships", Source);
        var arguments = new Dictionary<string, JsonElement>();

        if (reversed)
        {
            arguments["delta"] = JsonSerializer.SerializeToElement(new Vector2(2, 1));
            arguments["objectId"] = JsonSerializer.SerializeToElement("ship-1");
        }
        else
        {
            arguments["objectId"] = JsonSerializer.SerializeToElement("ship-1");
            arguments["delta"] = JsonSerializer.SerializeToElement(new Vector2(2, 1));
        }

        var enqueued = runtime.Enqueue(new CommandRequest("Movement", arguments, null));
        Assert.True(enqueued.Accepted, enqueued.Reason);

        var tick = runtime.Tick();
        Assert.True(tick.CommandExecuted);
        Assert.Null(tick.Error);

        return runtime.State();
    }
}
