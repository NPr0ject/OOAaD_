using System.Net;
using System.Net.Http.Json;
using System.Text;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Http;
using GameEngine.Runtime;
using GameEngine.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace GameEngine.Tests;

/// <summary>
/// Серверный HTTP-контракт: стабильная маршрутизация, масштабирование пула,
/// перенос матча, автотик, состояние/события/тик и защита запросов.
/// </summary>
public sealed class ServerApiTests
{
    private static string FileFor(string profile) =>
        Path.Combine(AppContext.BaseDirectory, "games", $"movement-{profile}.game");

    private static string[] ServerArgs() =>
        ["--server", "--file", FileFor("free"), "--urls", "http://127.0.0.1:0"];

    [Fact]
    public async Task State_list_events_and_manual_tick_are_available()
    {
        await using var app = MatchHttp.Build(ServerArgs());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var list = await http.GetFromJsonAsync<MatchSummaryView[]>("/api/matches");
        Assert.Contains(list!, item => item.Id == "movement-free" && item.Placement is 0 or 1);

        var move = new MatchCommand("Movement", "red", "move-1");
        using var posted = await http.PostAsJsonAsync("/api/matches/movement-free/commands", move);
        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);

        var tick = await http.PostAsync("/api/matches/movement-free/tick", null);
        Assert.Equal(HttpStatusCode.OK, tick.StatusCode);

        var state = await http.GetFromJsonAsync<MatchStateView>("/api/matches/movement-free");
        Assert.NotNull(state);
        Assert.True(state!.Tick >= 1);
        Assert.Contains(state.Objects, item => item.Id == "red" && item.Commands.Contains("Movement"));

        var feed = await http.GetFromJsonAsync<MatchEventFeedView>("/api/matches/movement-free/events?after=-1");
        Assert.NotNull(feed);
        Assert.True(feed!.Total >= 0);

        var portal = await http.GetStringAsync("/");
        Assert.Contains("<canvas", portal);
        Assert.Contains("const api = '/api'", portal);
        Assert.Contains("/matches", portal);
        Assert.Contains("simulation/start", portal);
        Assert.Contains("/admin", portal);
        var arena = await http.GetStringAsync("/arena?game=movement-free");
        Assert.Contains("AdaptiveGame", arena);
        await app.StopAsync();
    }

    [Fact]
    public async Task Admin_page_is_served_and_references_admin_state()
    {
        await using var app = MatchHttp.Build(ServerArgs());
        app.MapAdminEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var page = await http.GetStringAsync("/admin");
        Assert.Contains("панель сервера", page);
        Assert.Contains("/api/admin", page);
        Assert.Contains("workersBody", page);
        Assert.Contains("перенос", page.ToLowerInvariant());
        await app.StopAsync();
    }

    [Fact]
    public async Task Server_mode_supports_per_match_auto_tick()
    {
        await using var app = MatchHttp.Build(ServerArgs());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var before = (await http.GetFromJsonAsync<MatchStateView>("/api/matches/movement-free"))!.Tick;

        using var started = await http.PostAsync("/api/matches/movement-free/simulation/start?intervalMs=20", null);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        var advanced = false;
        while (DateTime.UtcNow < deadline)
        {
            var current = await http.GetFromJsonAsync<MatchStateView>("/api/matches/movement-free");
            if (current!.Tick > before)
            {
                advanced = true;
                break;
            }

            await Task.Delay(25);
        }

        Assert.True(advanced, "auto tick did not advance the server match");

        using var stopped = await http.PostAsync("/api/matches/movement-free/simulation/stop", null);
        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public async Task Admin_can_scale_workers_and_migrate_match()
    {
        await using var app = MatchHttp.Build(ServerArgs());
        app.MapAdminEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var scaled = await http.PostAsJsonAsync("/api/admin/workers/scale", new ScaleWorkersRequest(3));
        Assert.Equal(HttpStatusCode.OK, scaled.StatusCode);

        var state = await http.GetFromJsonAsync<AdminStateDocument>("/api/admin/state");
        Assert.NotNull(state);
        Assert.Equal(3, state!.Workers.Count);

        var target = (state.Matches.Single(item => item.Id == "movement-free").Placement + 1) % 3;
        using var migrated = await http.PostAsJsonAsync(
            "/api/admin/matches/movement-free/migrate", new MigrateMatchRequest(target));
        Assert.True(migrated.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK);
        var lifecycle = app.Services.GetRequiredService<MatchLifecycle>();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && lifecycle.PlacementOf("movement-free") != target)
        {
            await Task.Delay(20);
        }

        Assert.Equal(target, lifecycle.PlacementOf("movement-free"));
        Assert.NotEmpty(lifecycle.Migrations);
        await app.StopAsync();
    }

    [Fact]
    public async Task Maintenance_window_rejects_commands_with_503_and_validates_methods()
    {
        await using var app = MatchHttp.Build(ServerArgs());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var lifecycle = app.Services.GetRequiredService<MatchLifecycle>();
        var move = new MatchCommand("Movement", "red", "maintenance-1");

        using (lifecycle.EnterMaintenance())
        {
            using var blocked = await http.PostAsJsonAsync("/api/matches/movement-free/commands", move);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
        }

        using var allowed = await http.PostAsJsonAsync("/api/matches/movement-free/commands", move);
        Assert.Equal(HttpStatusCode.Accepted, allowed.StatusCode);
        using var wrongMethod = await http.DeleteAsync("/api/matches/movement-free/commands");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, wrongMethod.StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public async Task Oversized_request_is_rejected_with_json_error()
    {
        await using var app = MatchHttp.Build(ServerArgs());
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var payload = new string('x', 1_100_000);
        using var body = new StringContent(payload, Encoding.UTF8, "application/json");

        using var response = await http.PostAsync("/api/matches/movement-free/commands", body);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains("error", await response.Content.ReadAsStringAsync());
        await app.StopAsync();
    }

}

