using GameEngine.Http;
using GameEngine.Runtime;

if (args.Contains("--accounts"))
{
    await using var accounts = await AccountHttp.BuildAsync(args);
    await accounts.RunAsync();
    return 0;
}

if (args.Contains("--server"))
{
    await MatchHttp.RunAsync(args);
    return 0;
}

var fileIndex = Array.IndexOf(args, "--file");
if (fileIndex < 0 || fileIndex + 1 >= args.Length)
{
    Console.Error.WriteLine("Usage: GameEngine.Http --file <game-file> [--urls http://localhost:5099]");
    return 1;
}

var gameFile = args[fileIndex + 1];
if (!File.Exists(gameFile))
{
    Console.Error.WriteLine($"Game file was not found: {gameFile}");
    return 1;
}

var gameId = Path.GetFileNameWithoutExtension(gameFile);
var runtime = new GameHttpRuntime(gameId, File.ReadAllText(gameFile));

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(runtime);

var app = builder.Build();

app.MapGet("/", () => Results.Text(DashboardPage.HtmlDashboard, "text/html; charset=utf-8"));

app.MapGet("/api/health", (GameHttpRuntime game) => Results.Ok(new { status = "ok", game = gameId }));

app.MapGet("/api/state", (GameHttpRuntime game) => Results.Ok(game.State()));

app.MapPost("/api/commands", (CommandRequest request, GameHttpRuntime game) =>
{
    try
    {
        var result = game.Enqueue(request);
        return Results.Ok(new
        {
            accepted = result.Accepted,
            status = result.Status.ToString(),
            reason = result.Reason,
            sequence = result.Envelope?.Sequence,
            commandKey = result.Envelope?.CommandKey,
            idempotencyKey = result.Envelope?.IdempotencyKey
        });
    }
    catch (Exception exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
});

app.MapPost("/api/tick", (GameHttpRuntime game) =>
{
    var result = game.Tick();
    return Results.Ok(new
    {
        commandExecuted = result.CommandExecuted,
        sequence = result.Envelope?.Sequence,
        commandKey = result.Envelope?.CommandKey,
        error = result.Error?.Message
    });
});

app.MapPost("/api/pause", (GameHttpRuntime game) =>
{
    game.Pause();
    return Results.Ok(game.State());
});

app.MapPost("/api/resume", (GameHttpRuntime game) =>
{
    game.Resume();
    return Results.Ok(game.State());
});

app.MapGet("/api/snapshot", (GameHttpRuntime game) =>
    Results.Text(game.SnapshotJson(), "application/json"));

app.MapPost("/api/stop", (GameHttpRuntime game) =>
{
    game.Stop();
    return Results.Ok(game.State());
});

app.MapPost("/api/soft-stop", (GameHttpRuntime game) =>
{
    game.SoftStop();
    return Results.Ok(game.State());
});

// Перезапуск: snapshot -> пересоздание сессии -> restore -> Running.
app.MapPost("/api/restart", (GameHttpRuntime game) =>
{
    game.Restart();
    return Results.Ok(new { restarted = true, state = game.State() });
});

// Конструктор правил: POST правила в рантайме.
app.MapPost("/api/rules", (RuleSpecDto rule, GameHttpRuntime game) =>
{
    try
    {
        var added = game.AddRule(rule.ToSpec());
        return added
            ? Results.Ok(new { added = true, rule = rule.Name })
            : Results.Conflict(new { error = $"Rule '{rule.Name}' already exists." });
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
});

app.MapGet("/api/rules", (GameHttpRuntime game) =>
    Results.Ok(game.Session.Rules.Rules.Select(rule => rule.Name).ToArray()));

// Скоупы: дерево root -> game scope + thread -> scope карта.
app.MapGet("/api/scopes", (GameHttpRuntime game) => Results.Ok(ScopeIntrospection.Describe(game.Session.Scope)));

app.Run();
return 0;
