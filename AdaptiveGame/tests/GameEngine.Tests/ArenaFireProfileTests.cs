using System.Net;
using System.Net.Http.Json;
using GameEngine.Abstractions;
using GameEngine.Http;
using GameEngine.Server;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Policies.SpaceArena;
using GameEngine.Runtime;
using GameEngine.Serialization;

namespace GameEngine.Tests;

public sealed class ArenaFireProfileTests
{
    [Fact]
    public async Task Server_reports_the_documented_four_steps_and_resumes_after_restart()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "games", "arena-fire.game");
        await using var app = MatchHttp.Build(["--server", "--file", path, "--urls", "http://127.0.0.1:0"]);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(Assert.Single(app.Urls)) };
        const string match = "/api/matches/arena-fire";
        async Task<MatchOutcome> Act(string key, string action, string id)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var response = await http.PostAsJsonAsync(match + "/commands",
                new MatchCommand(action, id, key), timeout.Token);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var location = Assert.IsType<Uri>(response.Headers.Location);
            while (true)
            {
                var result = await http.GetFromJsonAsync<MatchOutcome>(location, timeout.Token);
                Assert.NotNull(result);
                if (result.Status != "Accepted")
                {
                    return result;
                }
                await Task.Delay(10, timeout.Token);
            }
        }

        var first = await Act("first", "Fire", "red");
        Assert.Contains("ProjectileSpawned", first.Events);
        using var restart = await http.PostAsync(match + "/restart", null);
        Assert.Equal(HttpStatusCode.NoContent, restart.StatusCode);
        var early = await Act("early", "Fire", "red");
        Assert.Equal("Rejected", early.Status);
        Assert.DoesNotContain("ProjectileSpawned", early.Events);
        Assert.Equal(1, early.Tick);
        var free = await Act("free", "Pulse", "blue");
        Assert.Contains("ProjectileSpawned", free.Events);
        Assert.DoesNotContain("AmmoSpent", free.Events);
        var last = await Act("last", "Fire", "red");
        Assert.Contains("AmmoSpent", last.Events);
        Assert.Equal(3, last.Tick);
        await app.StopAsync();
    }

    [Theory]
    [InlineData("Ammo", "1.5")]
    [InlineData("ReloadTicks", "-1")]
    public void Invalid_settings_fail_before_start(string property, string invalid)
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "games", "arena-fire.game"));
        var bad = source.Replace($"{property}: Number = 2", $"{property}: Number = {invalid}");
        var error = Assert.Throws<DslValidationException>(() => new DslCompiler(ArenaPolicies.Bindings).Compile(bad));
        Assert.Contains(property, error.Message);
    }

    [Fact]
    public void Restored_profile_keeps_reload_deadline_and_deduplicates_paid_shots()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "games", "arena-fire.game");
        var profile = new DslCompiler(ArenaPolicies.Bindings).CompileFile(path);
        GameBuildResult Create() => new GameBuilder(profile.Definition.Id,
                AdapterFactoryBuilder.Create(typeof(ArenaPolicies).Assembly), new InMemoryGameEventSink())
            .WithCompiledGame(profile)
            .WithAtomicSteps()
            .WithExceptionHandler(new ExceptionHandler { DefaultStrategy = new LogAndDropStrategy() })
            .Build();
        var game = Create();
        game.Session.Start();
        EnqueueResult Fire(string key, string action = "Fire", string id = "red") =>
            game.Session.Enqueue(action, new Dictionary<string, object?> { ["objectId"] = id }, key);
        Assert.True(Fire("first").Accepted);
        Assert.Null(game.Session.Tick().Error);
        Assert.Single(game.World.FindByType("Projectile"));
        var snapshot = game.Session.Snapshot();
        game = Create();
        SnapshotRestorer.Restore(snapshot, game.Session);
        Assert.Equal(EnqueueStatus.RejectedDuplicate, Fire("first").Status);
        Assert.True(Fire("early").Accepted);
        Assert.IsType<CommandRejectedException>(game.Session.Tick().Error);
        Assert.Equal(1, Convert.ToInt32(game.World.Find("red")!.Properties["Ammo"]));
        Assert.Single(game.World.FindByType("Projectile"));
        Assert.True(Fire("free", "Pulse", "blue").Accepted);
        Assert.Null(game.Session.Tick().Error);
        Assert.False(game.World.Find("blue")!.Properties.ContainsKey("Ammo"));
        Assert.Equal(2, game.World.Tick);
        Assert.True(Fire("last").Accepted);
        Assert.Null(game.Session.Tick().Error);
        Assert.Equal(0, Convert.ToInt32(game.World.Find("red")!.Properties["Ammo"]));
        Assert.Equal(3, game.World.FindByType("Projectile").Count());
    }
}
