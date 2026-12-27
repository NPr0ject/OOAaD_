using System.Net;
using System.Text.Json;
using GameEngine.Abstractions;
using GameEngine.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace GameEngine.Tests;

/// <summary>
/// Арена: живой просмотр игры. Проверяются лента событий после индекса,
/// JSON-безопасность данных, флаг авто-тика в состоянии и фоновый насос тиков.
/// </summary>
public sealed class ArenaTests
{
    private const string Source = """
        game "ArenaShips"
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

    private const string HeadingSource = """
        game "ArenaHeading"
        team Red
        object Unit {
            team: Red
            property Position: Vector2 = (0, 0)
            property Angle: Angle = turns(1, 4)
            property Speed: Number = 4
        }
        initial "red": Unit
        capability "Movement" = "heading.v1" on Unit
        """;

    private static CommandRequest Move(Vector2 delta, string idempotencyKey) =>
        new("Movement", new Dictionary<string, JsonElement>
        {
            ["objectId"] = JsonSerializer.SerializeToElement("ship-1"),
            ["delta"] = JsonSerializer.SerializeToElement(delta),
        }, idempotencyKey);

    [Fact]
    public void Events_feed_returns_only_new_events_after_index()
    {
        var runtime = new GameHttpRuntime("arena", Source);
        Assert.True(runtime.Enqueue(Move(new Vector2(2, 1), "e-1")).Accepted);
        Assert.True(runtime.Tick().CommandExecuted);

        var feed = runtime.Events(-1);
        Assert.Equal(feed.Total, feed.Events.Count);
        Assert.Contains(feed.Events, gameEvent => gameEvent.Type == "GameStarted");
        Assert.Equal(0, feed.Events.Min(gameEvent => gameEvent.Index));

        // Индекс события — позиция в полной ленте: запрос после последнего
        // индекса возвращает пустой хвост, а сам индекс сдвигает окно.
        var tail = runtime.Events(feed.Events.Max(gameEvent => gameEvent.Index));
        Assert.Equal(feed.Total, tail.Total);
        Assert.Empty(tail.Events);
    }

    [Fact]
    public void Events_feed_data_is_json_safe()
    {
        var runtime = new GameHttpRuntime("arena-heading", HeadingSource);
        var arguments = new Dictionary<string, JsonElement>
        {
            ["objectId"] = JsonSerializer.SerializeToElement("red"),
        };
        Assert.True(runtime.Enqueue(new CommandRequest("Movement", arguments, "e-2")).Accepted);
        Assert.True(runtime.Tick().CommandExecuted);

        var moved = runtime.Events(-1).Events.Single(gameEvent => gameEvent.Type == "ObjectMoved");
        // Вектор в данных заменяется строкой: словарь данных сериализуем как есть.
        Assert.IsType<string>(moved.Data["position"]);
        Assert.Equal("red", moved.Data["objectId"]);
    }

    [Fact]
    public void State_carries_the_auto_tick_flag()
    {
        var runtime = new GameHttpRuntime("arena", Source);
        Assert.False(runtime.State().AutoTick);

        runtime.Session.EnableAutoTick(TimeSpan.FromMilliseconds(50));
        Assert.True(runtime.State().AutoTick);

        runtime.Session.DisableAutoTick();
        Assert.False(runtime.State().AutoTick);
    }

    [Fact]
    public void Pump_executes_queued_commands_in_the_background()
    {
        var runtime = new GameHttpRuntime("arena", Source);
        Assert.True(runtime.Enqueue(Move(new Vector2(1, 0), "pump-1")).Accepted);

        using var cancellation = new CancellationTokenSource();
        SessionPump.Start(runtime, cancellation.Token);

        // Насос сам исполняет тики: позиция меняется без ручного /api/tick.
        Assert.True(
            SpinWait.SpinUntil(() => runtime.State().Tick >= 1, TimeSpan.FromSeconds(5)),
            $"Pump did not execute the command: Tick={runtime.State().Tick}.");
        Assert.Equal(new Vector2(1, 0), runtime.State().Objects.Single().Properties["Position"]);

        // Остановка игры — терминальный статус: насос завершается сам.
        runtime.Stop();
        Assert.True(
            SpinWait.SpinUntil(() => runtime.CurrentStatus == GameStatus.Stopped, TimeSpan.FromSeconds(2)),
            "Game did not reach the stopped status.");
    }

    [Fact]
    public async Task Arena_page_and_events_endpoint_are_served()
    {
        var runtime = new GameHttpRuntime("arena", Source);
        var builder = WebApplication.CreateBuilder(["--urls", "http://127.0.0.1:0"]);
        builder.Services.AddSingleton(runtime);
        await using var app = builder.Build();
        // Маршруты повторяют проводку single-режима из HttpEntry.MapDashboard.
        app.MapGet("/arena", () => Microsoft.AspNetCore.Http.Results.Text(
            ArenaPage.HtmlArena, "text/html; charset=utf-8"));
        app.MapGet("/api/events", (GameHttpRuntime game, int after) =>
            Microsoft.AspNetCore.Http.Results.Ok(game.Events(after)));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var page = await http.GetStringAsync("/arena");
        Assert.Contains("<canvas", page);
        Assert.Contains("requestAnimationFrame", page);

        Assert.True(runtime.Enqueue(Move(new Vector2(1, 0), "http-1")).Accepted);
        Assert.True(runtime.Tick().CommandExecuted);
        var feed = await http.GetFromJsonArenaFeedAsync("/api/events?after=-1");
        Assert.True(feed.Total > 0);
        Assert.Contains("TickCompleted", feed.Events);
        await app.StopAsync();
    }
}

/// <summary>Чтение ленты событий из JSON-ответа: имена полей camelCase.</summary>
internal static class ArenaFeedReader
{
    public static async Task<(int Total, List<string> Events)> GetFromJsonArenaFeedAsync(
        this HttpClient http, string url)
    {
        await using var stream = await http.GetStreamAsync(url);
        using var document = await JsonDocument.ParseAsync(stream);
        var total = document.RootElement.GetProperty("total").GetInt32();
        var events = document.RootElement.GetProperty("events").EnumerateArray()
            .Select(gameEvent => gameEvent.GetProperty("type").GetString()!)
            .ToList();
        return (total, events);
    }
}
