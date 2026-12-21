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
        var factories = files.ToDictionary(path => Path.GetFileNameWithoutExtension(path), Prepare,
            StringComparer.Ordinal).Values;
        var builder = WebApplication.CreateBuilder(hostArgs.ToArray());
        builder.Services.AddSingleton<IMatchEndpoint>(_ => new MatchLifecycle(factories));
        var app = builder.Build();
        // Запуск и проверка уникальности ID до приёма первого запроса.
        _ = app.Services.GetRequiredService<IMatchEndpoint>();
        const string commands = "/api/matches/{matchId}/commands";
        app.MapPost(commands, (string matchId, MatchCommand command, IMatchEndpoint endpoint) =>
        {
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
                EnqueueStatus.RejectedInvalid => Results.BadRequest(body),
                EnqueueStatus.RejectedQueueFull => Results.Json(body, statusCode: 429),
                _ => Results.Conflict(body)
            };
        });
        app.MapGet(commands + "/{sequence:long}", (string matchId, long sequence, IMatchEndpoint endpoint) =>
            endpoint.Find(matchId, sequence) is { } outcome ? Results.Ok(outcome) : Results.NotFound());
        return app;
    }

    private static Func<IGameEventSink, GameBuilder> Prepare(string path)
    {
        var game = new DslCompiler(MovementPolicies.Bindings).CompileFile(path);
        var id = Path.GetFileNameWithoutExtension(path);
        var adapters = AdapterFactoryBuilder.Create(typeof(MovementPolicies).Assembly);
        return events => new GameBuilder(id, adapters, events).WithCompiledGame(game);
    }
}
