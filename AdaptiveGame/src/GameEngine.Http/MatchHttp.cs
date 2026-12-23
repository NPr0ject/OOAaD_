using System.Net;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Policies.SpaceArena;
using GameEngine.Runtime;
using GameEngine.Server;
using Microsoft.AspNetCore.Identity;

namespace GameEngine.Http;

internal sealed record MatchMode(string Name, string Profile, string RulesHash);
internal sealed record ModeCatalog(string DefaultMode, IReadOnlyList<MatchMode> Modes);

public static class MatchHttp
{
    public static async Task RunAsync(string[] args)
    {
        await using var app = Build(args);
        await app.RunAsync();
    }

    public static WebApplication Build(string[] args)
    {
        var app = CreateBuilder(args).Build();
        MapMatches(app, requireAccount: false);
        return app;
    }

    internal static WebApplicationBuilder CreateBuilder(string[] args, MatchmakingOptions? matchmaking = null)
    {
        if (args.Contains("--accounts"))
        {
            throw new ArgumentException("Use AccountHttp.BuildAsync for authenticated matches.");
        }
        var files = new List<string>();
        var hostArgs = new List<string>();
        var tokens = new Queue<string>(args);
        while (tokens.TryDequeue(out var token))
        {
            if (token == "--file")
            {
                if (!tokens.TryDequeue(out var path))
                {
                    throw new ArgumentException("Expected a path after --file.");
                }
                files.Add(path);
            }
            else if (token != "--server")
            {
                hostArgs.Add(token);
            }
        }

        if (files.Count == 0)
        {
            throw new ArgumentException("Expected --file <game-file> in server mode.");
        }
        var profiles = files.ToDictionary(path => Path.GetFileNameWithoutExtension(path), Prepare,
            StringComparer.Ordinal);
        var builder = WebApplication.CreateBuilder(hostArgs.ToArray());
        ConfigureLocalBinding(builder);
        var defaultMode = Path.GetFileNameWithoutExtension(files[0]);
        builder.Services.AddSingleton(services =>
        {
            var matches = services.GetRequiredService<MatchLifecycle>();
            return new ModeCatalog(defaultMode, profiles.Select(p =>
                new MatchMode(p.Key, p.Value.Definition.Id, matches.GetProfileRulesHash(p.Key))).ToArray());
        });
        builder.Services.AddSingleton(_ => new MatchLifecycle(profiles.Select(p =>
            new Func<IGameEventSink, GameBuilder>(events => p.Value.Create(p.Key, events)))));
        builder.Services.AddSingleton<IMatchEndpoint>(services => services.GetRequiredService<MatchLifecycle>());
        builder.Services.AddSingleton(services =>
        {
            var matches = services.GetRequiredService<MatchLifecycle>();
            return new MatchmakingQueue(matches.GetProfileRulesHash(defaultMode), pair =>
            {
                var mode = pair.Mode ?? defaultMode;
                var profile = profiles[mode];
                return matches.StartLobbyMatch(pair, mode, profile.Create, game =>
                {
                    var events = game.Session.Events;
                    new SelectModeCommand(game.World, events, mode).Execute();
                    new DistributeTeamsCommand(game.World, events, [pair.First, pair.Second],
                        game.Definition.Teams.Select(team => team.Name).ToArray()).Execute();
                    new StartLobbyCommand(game.World, events).Execute();
                });
            }, defaultMode, matchmaking?.Ratings, matchmaking?.Window, matchmaking?.Clock);
        });
        return builder;
    }

    internal static void MapMatches(WebApplication app, bool requireAccount)
    {
        // Запуск и проверка уникальности ID до приёма первого запроса.
        _ = app.Services.GetRequiredService<IMatchEndpoint>();
        var matches = app.MapGroup("/api/matches/{matchId}");
        var accountKey = new object();
        if (requireAccount)
        {
            matches.RequireAuthorization();
            matches.AddEndpointFilter(async (context, next) =>
            {
                var http = context.HttpContext;
                var users = http.RequestServices.GetRequiredService<UserManager<IdentityUser>>();
                var account = await users.GetUserAsync(http.User);
                var lifecycle = http.RequestServices.GetRequiredService<MatchLifecycle>();
                if (account is null || http.Request.RouteValues["matchId"] is not string id ||
                    !lifecycle.CanAccess(id, account.Id))
                {
                    return Results.NotFound();
                }
                http.Items[accountKey] = account.Id;
                http.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });
        }
        matches.MapPost("/commands", (string matchId, MatchRequest request,
            HttpContext http, IMatchEndpoint endpoint) =>
        {
            if (!request.TryRead(out var command))
            {
                return Results.BadRequest(new { status = "RejectedInvalid", error = "Invalid arguments." });
            }
            var receipt = endpoint.Submit(matchId, command, http.Items[accountKey] as string);
            if (receipt is null)
            {
                return Results.NotFound();
            }
            var body = new { status = receipt.Status.ToString(), receipt.Sequence };
            return receipt.Status switch
            {
                EnqueueStatus.Accepted => Results.Accepted(
                    $"/api/matches/{Uri.EscapeDataString(matchId)}/commands/{receipt.Sequence}", body),
                EnqueueStatus.RejectedInvalid => Results.BadRequest(new { body.status, body.Sequence, receipt.Error }),
                EnqueueStatus.RejectedQueueFull => Results.Json(body, statusCode: 429),
                _ => Results.Conflict(body)
            };
        });
        matches.MapGet("/commands/{sequence:long}", (string matchId, long sequence, IMatchEndpoint endpoint) =>
            endpoint.Find(matchId, sequence) is { } outcome ? Results.Ok(outcome) : Results.NotFound());
        matches.MapPost("/restart", (string matchId, IMatchEndpoint endpoint) =>
            endpoint.Restart(matchId) switch
            {
                RestartStatus.Restarted => Results.NoContent(),
                RestartStatus.NotFound => Results.NotFound(),
                _ => Results.Conflict()
            });
    }

    internal static void ConfigureLocalBinding(WebApplicationBuilder builder)
    {
        var urls = (builder.Configuration["urls"] ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var url in urls)
        {
            RequireLoopback(url);
        }

        // Freeze endpoint configuration so a settings reload cannot change the validated bindings.
        var kestrel = new ConfigurationBuilder().AddInMemoryCollection(builder.Configuration
            .GetSection("Kestrel").AsEnumerable(makePathsRelative: true)).Build();
        var endpoints = kestrel.GetSection("Endpoints").GetChildren().ToArray();
        foreach (var endpoint in endpoints)
        {
            RequireLoopback(endpoint["Url"]);
        }

        if (endpoints.Length == 0)
        {
            if (urls.Length == 0 && (!string.IsNullOrWhiteSpace(builder.Configuration["http_ports"]) ||
                !string.IsNullOrWhiteSpace(builder.Configuration["https_ports"])))
            {
                throw new ArgumentException("Server mode requires a loopback URL instead of a port-only binding.");
            }

            if (urls.Length == 0)
            {
                urls = ["http://localhost:5000"];
            }

            foreach (var (url, index) in urls.Select((url, index) => (url, index)))
            {
                kestrel[$"Endpoints:Local{index}:Url"] = url;
            }
        }

        // Keep the validated Kestrel endpoints authoritative even if host settings reload.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [WebHostDefaults.PreferHostingUrlsKey] = "false"
        });
        builder.WebHost.ConfigureKestrel(options => options.Configure(kestrel, reloadOnChange: false));
    }

    private static void RequireLoopback(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            var address = BindingAddress.Parse(url);
            if ((address.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
                 address.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) &&
                string.IsNullOrEmpty(address.PathBase) &&
                (string.Equals(address.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                 IPAddress.TryParse(address.Host, out var ip) && IPAddress.IsLoopback(ip)))
            {
                return;
            }
        }

        throw new ArgumentException("Server mode requires loopback URLs (localhost, 127.0.0.1, or [::1]).");
    }

    private static MatchProfile Prepare(string path) =>
        new(new DslCompiler(MovementPolicies.Bindings).CompileFile(path));

    private sealed record MatchProfile(CompiledGame Compiled)
    {
        public GameDefinition Definition => Compiled.Definition;
        public GameBuilder Create(string id, IGameEventSink events) =>
            new GameBuilder(id, AdapterFactoryBuilder.Create(typeof(MovementPolicies).Assembly), events)
                .WithCompiledGame(Compiled);
    }
}
