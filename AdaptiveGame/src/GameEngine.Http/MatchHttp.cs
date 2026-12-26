using System.Net;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Policies.SpaceArena;
using GameEngine.Runtime;
using GameEngine.Server;

namespace GameEngine.Http;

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

    internal static WebApplicationBuilder CreateBuilder(string[] args)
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
        var primary = profiles[Path.GetFileNameWithoutExtension(files[0])];
        builder.Services.AddSingleton(_ => new MatchmakingQueue(primary.RulesHash));
        builder.Services.AddSingleton<IMatchEndpoint>(_ => new MatchLifecycle(profiles.Values.Select(p => p.Create)));
        return builder;
    }

    internal static void MapMatches(WebApplication app, bool requireAccount)
    {
        // Запуск и проверка уникальности ID до приёма первого запроса.
        _ = app.Services.GetRequiredService<IMatchEndpoint>();
        var matches = app.MapGroup("/api/matches/{matchId}");
        if (requireAccount)
        {
            matches.RequireAuthorization();
        }
        matches.MapPost("/commands", (string matchId, MatchRequest request, IMatchEndpoint endpoint) =>
        {
            if (!request.TryRead(out var command))
            {
                return Results.BadRequest(new { status = "RejectedInvalid", error = "Invalid arguments." });
            }
            var receipt = endpoint.Submit(matchId, command);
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

    private static (string RulesHash, Func<IGameEventSink, GameBuilder> Create) Prepare(string path)
    {
        var game = new DslCompiler(MovementPolicies.Bindings).CompileFile(path);
        var id = Path.GetFileNameWithoutExtension(path);
        return (game.Definition.Hash, events => new GameBuilder(id, AdapterFactoryBuilder.Create(typeof(MovementPolicies).Assembly),
            events).WithCompiledGame(game));
    }
}
