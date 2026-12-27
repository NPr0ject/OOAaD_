using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GameEngine.Http;
using GameEngine.Serialization;
using GameEngine.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace GameEngine.Tests;

/// <summary>Админ-эндпоинты dump/restore/state над всеми играми сервера.</summary>
public sealed class AdminEndpointTests
{
    private static string FileFor(string profile) =>
        Path.Combine(AppContext.BaseDirectory, "games", $"movement-{profile}.game");

    [Fact]
    public async Task Dump_then_restore_returns_the_match_to_the_dumped_tick()
    {
        await using var app = MatchHttp.Build(ServerArgs());
        app.MapAdminEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        const string commands = "/api/matches/movement-heading/commands";
        var move = new MatchCommand("Movement", "red", "first");
        Assert.Equal(HttpStatusCode.Accepted, (await http.PostAsJsonAsync(commands, move)).StatusCode);
        await WaitApplied(http, commands + "/1");

        var dump = await http.PostAsync("/api/admin/dump", null);
        Assert.Equal(HttpStatusCode.OK, dump.StatusCode);
        var document = await dump.Content.ReadFromJsonAsync<AdminDumpDocument>();
        var entry = Assert.Single(document!.Games);
        Assert.Equal("movement-heading", entry.MatchId);
        var restoredTick = GameSnapshotSerializer.FromJson(entry.Snapshot).Tick;
        Assert.Equal(1, restoredTick);

        var second = move with { IdempotencyKey = "second" };
        var posted = await http.PostAsJsonAsync(commands, second);
        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        var advanced = await WaitApplied(http, commands + "/2");
        Assert.Equal(2, advanced.Tick);

        using var restore = await http.PostAsJsonAsync("/api/admin/restore", document);
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        var result = await restore.Content.ReadFromJsonAsync<AdminRestoreResult>();
        Assert.Equal(1, result!.Restored);
        Assert.Equal(0, result.Skipped);
        Assert.Equal("movement-heading", Assert.Single(result.Games).MatchId);

        var replay = await http.PostAsync("/api/admin/dump", null);
        var replayed = await replay.Content.ReadFromJsonAsync<AdminDumpDocument>();
        Assert.Equal(restoredTick, GameSnapshotSerializer.FromJson(Assert.Single(replayed!.Games).Snapshot).Tick);

        var next = move with { IdempotencyKey = "third" };
        var resumed = await http.PostAsJsonAsync(commands, next);
        Assert.Equal(HttpStatusCode.Accepted, resumed.StatusCode);
        var outcome = await WaitApplied(http, commands + "/2");
        Assert.Equal(restoredTick + 1, outcome.Tick);
        var position = Assert.IsType<JsonElement>(outcome.Properties!["Position"]);
        Assert.Equal(8, position.GetProperty("y").GetDouble(), 8);
        await app.StopAsync();
    }

    [Fact]
    public async Task Restore_of_unknown_match_is_skipped_without_failing_the_request()
    {
        await using var app = MatchHttp.Build(ServerArgs());
        app.MapAdminEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var dump = await http.PostAsync("/api/admin/dump", null);
        var document = await dump.Content.ReadFromJsonAsync<AdminDumpDocument>();
        var unknown = new AdminDumpDocument(DateTimeOffset.UtcNow,
            [new AdminDumpGame("missing", document!.Games[0].Snapshot)]);

        using var restore = await http.PostAsJsonAsync("/api/admin/restore", unknown);
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
        var result = await restore.Content.ReadFromJsonAsync<AdminRestoreResult>();
        Assert.Equal(0, result!.Restored);
        Assert.Equal(1, result.Skipped);
        var skipped = Assert.Single(result.Games);
        Assert.Equal("missing", skipped.MatchId);
        Assert.Contains("not found", skipped.Reason, StringComparison.OrdinalIgnoreCase);
        await app.StopAsync();
    }

    [Fact]
    public async Task Restore_of_invalid_or_empty_body_returns_400()
    {
        await using var app = MatchHttp.Build(ServerArgs());
        app.MapAdminEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var garbage = new StringContent("{{{not json", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/api/admin/restore", garbage)).StatusCode);
        using var empty = new StringContent(string.Empty, Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/api/admin/restore", empty)).StatusCode);
        using var brokenSnapshot = new StringContent(
            """{"games":[{"matchId":"movement-heading","snapshot":"not a snapshot"}]}""",
            Encoding.UTF8, "application/json");
        var response = await http.PostAsync("/api/admin/restore", brokenSnapshot);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("error", await response.Content.ReadAsStringAsync());
        await app.StopAsync();
    }

    [Fact]
    public async Task Admin_state_lists_matches_with_worker_placement()
    {
        await using var app = MatchHttp.Build(ServerArgs());
        app.MapAdminEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await http.GetAsync("/api/admin/state");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var state = await response.Content.ReadFromJsonAsync<AdminStateDocument>();
        Assert.Equal("Running", state!.ServerState);
        var match = Assert.Single(state.Matches, info => info.Id == "movement-heading");
        Assert.True(match.Placement is 0 or 1);
        await app.StopAsync();
    }

    [Fact]
    public async Task Single_hosting_supports_dump_and_state_but_not_restore()
    {
        var builder = WebApplication.CreateBuilder(["--urls", "http://127.0.0.1:0"]);
        builder.Services.AddSingleton(new GameHttpRuntime(
            "movement-heading", await File.ReadAllTextAsync(FileFor("heading"))));
        await using var app = builder.Build();
        app.MapAdminEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using var dump = await http.PostAsync("/api/admin/dump", null);
        Assert.Equal(HttpStatusCode.OK, dump.StatusCode);
        var document = await dump.Content.ReadFromJsonAsync<AdminDumpDocument>();
        Assert.Equal("movement-heading", Assert.Single(document!.Games).MatchId);

        using var state = await http.GetAsync("/api/admin/state");
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        var summary = await state.Content.ReadFromJsonAsync<AdminStateDocument>();
        Assert.Equal("Running", summary!.ServerState);
        Assert.Single(summary.Matches, info => info.Id == "movement-heading");

        using var restore = await http.PostAsJsonAsync("/api/admin/restore", document);
        Assert.Equal(HttpStatusCode.NotImplemented, restore.StatusCode);
        Assert.Contains("server hosting mode", await restore.Content.ReadAsStringAsync());
        await app.StopAsync();
    }

    private static string[] ServerArgs() =>
        ["--server", "--file", FileFor("heading"), "--urls", "http://127.0.0.1:0"];
    private static async Task<MatchOutcome> WaitApplied(HttpClient http, string path)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var outcome = await http.GetFromJsonAsync<MatchOutcome>(path, timeout.Token);
            Assert.NotNull(outcome);
            if (outcome.Status != "Accepted")
            {
                return outcome;
            }

            await Task.Delay(10, timeout.Token);
        }
    }
}
