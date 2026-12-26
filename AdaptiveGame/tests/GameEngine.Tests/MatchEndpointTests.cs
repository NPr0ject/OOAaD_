using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Http;
using GameEngine.Runtime;
using GameEngine.Server;
using Microsoft.Extensions.DependencyInjection;

namespace GameEngine.Tests;

public sealed class MatchEndpointTests
{
    private static string FileFor(string profile) =>
        Path.Combine(AppContext.BaseDirectory, "games", $"movement-{profile}.game");

    [Fact]
    public async Task Required_and_optional_arguments_bind_by_name_before_admission()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "arguments.game");
        await using var app = MatchHttp.Build(["--server", "--file", path, "--urls", "http://127.0.0.1:0"]);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        const string url = "/api/matches/arguments/commands";
        var move = new MatchCommand("Movement", "red", "one");
        var scenario = app.Services.GetRequiredService<IMatchEndpoint>();
        var delta = new { x = 4, y = 1 };
        Assert.Equal(EnqueueStatus.RejectedInvalid, scenario.Submit("arguments", move)!.Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(url, move)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(url, new
        {
            move.Key, move.ObjectId, move.IdempotencyKey, arguments = new { amount = "3", delta }
        })).StatusCode);
        using var sent = await http.PostAsJsonAsync(url, new
        {
            move.Key, move.ObjectId, move.IdempotencyKey, arguments = new { amount = 3, delta }
        });
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
        var first = await WaitForResult(http, url + "/1");
        AssertPosition(first, 1, 4, 1);
        Assert.Equal(7, Assert.IsType<JsonElement>(first.Properties!["Fuel"]).GetDouble());

        var args = new Dictionary<string, object?> { ["delta"] = Vector2.UnitX };
        var second = move with { IdempotencyKey = "two", Arguments = args };
        Assert.Equal(2L, scenario.Submit("arguments", second)!.Sequence);
        args.Clear();
        var result = await WaitForResult(http, url + "/2");
        AssertPosition(result, 2, 5, 1);
        Assert.Equal(6, Assert.IsType<JsonElement>(result.Properties!["Fuel"]).GetDouble());
        await app.StopAsync();
    }

    [Fact]
    public async Task Named_vectors_follow_the_target_signature_across_matches_and_restart()
    {
        var games = Path.Combine(AppContext.BaseDirectory, "games");
        await using var app = MatchHttp.Build(["--server", "--file", Path.Combine(games, "starships.game"),
            "--file", Path.Combine(games, "tanks.game"), "--urls", "http://127.0.0.1:0"]);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        const string first = "/api/matches/starships/commands";
        const string second = "/api/matches/tanks/commands";
        var vector = new { y = 2, x = 3 };
        object Move(string objectId, object arguments, string idempotencyKey = "one") =>
            new { arguments, key = "Movement", objectId, idempotencyKey };

        foreach (var invalid in new object[]
        {
            new { cells = vector }, new { delta = "3" }, new { delta = new { x = 3 } },
            new { delta = new { x = 3, y = false } }, new { ship = "other" }, new { objectId = "other" }
        })
        {
            using var rejected = await http.PostAsJsonAsync(first, Move("ship-1", invalid));
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Contains("RejectedInvalid", await rejected.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(first + "/1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await http.PostAsJsonAsync(second, Move("tank-1", new { delta = vector }))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted,
            (await http.PostAsJsonAsync(first, Move("ship-1", new { delta = vector }))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted,
            (await http.PostAsJsonAsync(second, Move("tank-1", new { cells = vector }))).StatusCode);
        var initial = await WaitForResult(http, first + "/1");
        AssertPosition(initial, 1, 3, 2);
        Assert.Equal(99, Assert.IsType<JsonElement>(initial.Properties!["Fuel"]).GetDouble());
        AssertPosition(await WaitForResult(http, second + "/1"), 1, 7, 4);

        Assert.Equal(HttpStatusCode.NoContent,
            (await http.PostAsync("/api/matches/starships/restart", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await http.PostAsJsonAsync(first, Move("ship-1", new { delta = true }, "two"))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted,
            (await http.PostAsJsonAsync(first, new MatchCommand("Movement", "ship-1", "two"))).StatusCode);
        AssertPosition(await WaitForResult(http, first + "/2"), 2, 4, 2);
        await app.StopAsync();
    }

    [Fact]
    public async Task Restart_keeps_policy_history_and_rejected_sequence_without_replaying_a_step()
    {
        await using var app = MatchHttp.Build(["--server", "--file", FileFor("heading"),
            "--file", FileFor("tracks"), "--urls", "http://127.0.0.1:0"]);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        const string heading = "/api/matches/movement-heading";
        const string tracks = "/api/matches/movement-tracks";
        var move = new MatchCommand("Movement", "red", "first");
        var invalid = new MatchCommand("Unknown", "red", "bad");

        async Task<MatchOutcome> Send(string match, MatchCommand command, int sequence)
        {
            using var response = await http.PostAsJsonAsync(match + "/commands", command);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var path = $"{match}/commands/{sequence}";
            Assert.Equal(path, response.Headers.Location!.OriginalString);
            return await WaitForResult(http, path);
        }

        AssertMovement(await Send(heading, move, 1), 1, 0, 4);
        AssertMovement(await Send(tracks, move, 1), 1, 6, 0);
        Assert.Equal("Rejected", (await Send(heading, invalid, 2)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync("/api/matches/missing/restart", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await http.PostAsync(heading + "/restart", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsJsonAsync(heading + "/commands", move)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsJsonAsync(heading + "/commands", invalid)).StatusCode);

        var next = move with { IdempotencyKey = "second" };
        AssertMovement(await Send(heading, next, 3), 2, 0, 8);
        Assert.Equal("Rejected", (await WaitForResult(http, heading + "/commands/2")).Status);
        AssertMovement(await WaitForResult(http, heading + "/commands/1"), 1, 0, 4);
        AssertMovement(await Send(tracks, next, 2), 2, 12, 0);
        await app.StopAsync();
    }

    [Fact]
    public void Restart_refuses_pending_work_then_replaces_scope_without_replaying_it()
    {
        using var busy = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var scopes = new List<string>();
        var timeout = TimeSpan.FromSeconds(10);
        GameBuilder Build(string id, IGameEventSink events, Action<GameCommandContext> act) =>
            new GameBuilder(id, AdapterFactoryBuilder.Create(), events)
                .WithTeam("Red")
                .WithObjectType("Unit", type => type
                    .Capability("Act", (context, _, _) => new DelegateCommand(() => act(context))))
                .WithInitialObject("a", "Unit");

        using var matches = new MatchLifecycle([
            events => Build("other", events, _ =>
            {
                busy.Set();
                release.Wait(timeout);
            }),
            events => Build("target", events, context => scopes.Add(context.Scope.Id))
        ], workers: 1);
        var act = new MatchCommand("Act", "a", "one");
        try
        {
            Assert.Equal(1L, matches.Submit("other", act)!.Sequence);
            Assert.True(busy.Wait(timeout));
            Assert.Equal(1L, matches.Submit("target", act)!.Sequence);
            Assert.Equal(RestartStatus.Conflict, matches.Restart("target"));
            Assert.Equal("Accepted", matches.Find("target", 1)!.Status);
        }
        finally
        {
            release.Set();
        }

        Assert.True(SpinWait.SpinUntil(() => matches.Find("target", 1)?.Status == "Applied", timeout));
        Assert.Equal(RestartStatus.Restarted, matches.Restart("target"));
        Assert.Equal(2L, matches.Submit("target", act with { IdempotencyKey = "two" })!.Sequence);
        matches.Dispose();
        Assert.Equal(2, matches.Find("target", 2)!.Tick);
        Assert.Equal(2, scopes.Count);
        Assert.NotEqual(scopes[0], scopes[1]);
    }

    [Fact]
    public void Incompatible_factory_leaves_the_original_session_attached()
    {
        var fingerprint = "first";
        using var matches = new MatchLifecycle([events =>
            new GameBuilder("one", AdapterFactoryBuilder.Create(), events)
                .WithBehaviorFingerprint(fingerprint)
                .WithTeam("Red")
                .WithObjectType("Unit", type => type
                    .Capability("Act", (_, _, _) => new DelegateCommand(() => { })))
                .WithInitialObject("a", "Unit")]);
        fingerprint = "changed";
        Assert.Throws<NotSupportedException>(() => matches.Restart("one"));
        Assert.Equal(1L, matches.Submit("one", new MatchCommand("Act", "a", "first"))!.Sequence);
        matches.Dispose();
        Assert.Equal("Applied", matches.Find("one", 1)!.Status);
        Assert.Equal(RestartStatus.Conflict, matches.Restart("one"));
    }

    [Fact]
    public void Shutdown_drains_accepted_commands_on_worker_and_closes_admission()
    {
        var threads = new List<string?>();
        using var matches = new MatchLifecycle([events =>
            new GameBuilder("one", AdapterFactoryBuilder.Create(), events)
                .WithTeam("Red")
                .WithObjectType("Unit", type => type
                    .Capability("Act", (_, _, _) => new DelegateCommand(() =>
                        threads.Add(Thread.CurrentThread.Name)))
                    .Capability("Fail", (_, _, _) => throw new InvalidOperationException("failure")))
                .WithInitialObject("a", "Unit")], workers: 1);
        var act = new MatchCommand("Act", "a", "first");
        Assert.Equal(1L, matches.Submit("one", act)!.Sequence);
        Assert.Equal(2L, matches.Submit("one", new MatchCommand("Fail", "a", "bad"))!.Sequence);
        Assert.Equal(3L, matches.Submit("one", act with { IdempotencyKey = "second" })!.Sequence);
        matches.Dispose();

        Assert.Equal(new[] { "game-worker-0", "game-worker-0" }, threads);
        Assert.Equal("Failed", matches.Find("one", 2)!.Status);
        Assert.Equal("CommandFailed", Assert.Single(matches.Find("one", 2)!.Events));
        var last = matches.Find("one", 3)!;
        Assert.Equal("Applied", last.Status);
        Assert.Equal(2, last.Tick);
        Assert.Equal("TickCompleted", Assert.Single(last.Events));
        Assert.Equal(EnqueueStatus.RejectedNotRunning, matches.Submit("one", act)!.Status);
    }

    [Fact]
    public void Duplicate_match_ids_do_not_replace_the_first_match()
    {
        var path = FileFor("heading");
        Assert.Throws<ArgumentException>(() => MatchHttp.Build(["--server", "--file", path, "--file", path]));
    }

    [Theory]
    [InlineData("--urls", "http://0.0.0.0:0")]
    [InlineData("--urls", "http://127.0.0.1:0;http://[::]:0")]
    [InlineData("--Kestrel:Endpoints:Match:Url", "http://0.0.0.0:0")]
    public void Server_mode_rejects_non_loopback_bindings_before_start(string option, string address)
    {
        var error = Assert.Throws<ArgumentException>(() =>
            MatchHttp.Build(["--server", "--file", FileFor("heading"), option, address]));
        Assert.Contains("loopback", error.Message);
    }

    [Fact]
    public async Task Server_mode_uses_the_validated_kestrel_endpoint_snapshot()
    {
        const string endpointKey = "Kestrel:Endpoints:Match:Url";
        await using var app = MatchHttp.Build(["--server", "--file", FileFor("heading"),
            "--" + endpointKey, "http://127.0.0.1:0"]);
        app.Configuration[endpointKey] = "http://0.0.0.0:0";
        await app.StartAsync();
        var address = new Uri(Assert.Single(app.Urls));
        Assert.Equal("127.0.0.1", address.Host);
        Assert.NotEqual(0, address.Port);
        using var http = new HttpClient { BaseAddress = address };
        using var response = await http.PostAsJsonAsync("/api/matches/movement-heading/commands",
            new MatchCommand("Movement", "red", "first"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public async Task Paid_rejection_keeps_the_committed_position_while_free_match_continues()
    {
        await using var app = MatchHttp.Build(["--server", "--file", FileFor("paid"),
            "--file", FileFor("free"), "--urls", "http://127.0.0.1:0"]);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        foreach (var profile in new[] { "paid", "free" })
        {
            var path = $"/api/matches/movement-{profile}/commands";
            foreach (var key in new[] { "one", "two" })
            {
                using var post = await http.PostAsJsonAsync(path, new MatchCommand("Movement", "red", key));
                Assert.Equal(HttpStatusCode.Accepted, post.StatusCode);
            }
        }

        var paid = await WaitForResult(http, "/api/matches/movement-paid/commands/2");
        var free = await WaitForResult(http, "/api/matches/movement-free/commands/2");
        Assert.Equal("Rejected", paid.Status);
        Assert.Equal("ActionRejected", Assert.Single(paid.Events));
        Assert.Equal(1, paid.Tick);
        Assert.Equal(1, Assert.IsType<JsonElement>(paid.Properties!["Position"]).GetProperty("x").GetDouble());
        Assert.Equal(0, Assert.IsType<JsonElement>(paid.Properties["Fuel"]).GetDouble());
        Assert.Equal("Applied", free.Status);
        Assert.Equal(2, free.Tick);
        Assert.Equal(2, Assert.IsType<JsonElement>(free.Properties!["Position"]).GetProperty("x").GetDouble());
        Assert.Equal(1, Assert.IsType<JsonElement>(free.Properties["Fuel"]).GetDouble());
        await app.StopAsync();
    }

    [Fact]
    public async Task Http_and_scenario_share_one_endpoint_with_independent_worker_results()
    {
        await using var app = MatchHttp.Build(["--server", "--file", FileFor("heading"),
            "--file", FileFor("tracks"), "--urls", "http://127.0.0.1:0"]);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var scenario = app.Services.GetRequiredService<IMatchEndpoint>();
        var move = new MatchCommand("Movement", "red", "first");
        const string heading = "/api/matches/movement-heading/commands";
        const string tracks = "/api/matches/movement-tracks/commands";

        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync("/api/tick", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await http.PostAsJsonAsync("/api/matches/missing/commands", move)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await http.PostAsJsonAsync(heading, move with { IdempotencyKey = "" })).StatusCode);

        var posts = await Task.WhenAll(http.PostAsJsonAsync(heading, move), http.PostAsJsonAsync(tracks, move));
        Assert.All(posts, response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
        Assert.Equal(heading + "/1", posts[0].Headers.Location!.OriginalString);
        Assert.Equal(tracks + "/1", posts[1].Headers.Location!.OriginalString);
        Assert.Equal(EnqueueStatus.RejectedDuplicate, scenario.Submit("movement-heading", move)!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await http.PostAsJsonAsync(tracks, move)).StatusCode);

        AssertMovement(await WaitForResult(http, heading + "/1"), 1, 0, 4);
        AssertMovement(await WaitForResult(http, tracks + "/1"), 1, 6, 0);

        var rejected = new MatchCommand("Unknown", "red", "bad");
        Assert.Equal(2L, scenario.Submit("movement-heading", rejected)!.Sequence);
        var failure = await WaitForResult(http, heading + "/2");
        Assert.Equal("Rejected", failure.Status);
        Assert.Equal(1, failure.Tick);
        Assert.Equal("ActionRejected", Assert.Single(failure.Events));
        Assert.Null(scenario.Find("movement-tracks", 2));

        Assert.Equal(3L, scenario.Submit("movement-heading", move with { IdempotencyKey = "second" })!.Sequence);
        AssertMovement(await WaitForResult(http, heading + "/3"), 2, 0, 8);
        AssertMovement(await WaitForResult(http, heading + "/1"), 1, 0, 4);
        await app.StopAsync();
    }

    private static async Task<MatchOutcome> WaitForResult(HttpClient http, string path)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var result = await http.GetFromJsonAsync<MatchOutcome>(path, timeout.Token);
            Assert.NotNull(result);
            if (result.Status != "Accepted")
            {
                return result;
            }
            await Task.Delay(10, timeout.Token);
        }
    }

    private static void AssertMovement(MatchOutcome result, int tick, double x, double y)
    {
        AssertPosition(result, tick, x, y);
        Assert.Equal(new[] { "ObjectMoved", "TickCompleted" }, result.Events);
    }

    private static void AssertPosition(MatchOutcome result, int tick, double x, double y)
    {
        Assert.Equal("Applied", result.Status);
        Assert.Equal(tick, result.Tick);
        var position = Assert.IsType<JsonElement>(result.Properties!["Position"]);
        Assert.Equal(x, position.GetProperty("x").GetDouble(), 8);
        Assert.Equal(y, position.GetProperty("y").GetDouble(), 8);
    }
}
