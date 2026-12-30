using GameEngine.Http;
using GameEngine.Runtime;

// Точка входа: режим выбирается по аргументам — accounts / server / локальный запуск.
return await HttpEntry.Runners[HttpEntry.Mode(args)](args);

/// <summary>Запуск в одном из трёх режимов: таблица обработчиков вместо цепочки if.</summary>
internal static class HttpEntry
{
    internal static readonly IReadOnlyDictionary<string, Func<string[], Task<int>>> Runners =
        new Dictionary<string, Func<string[], Task<int>>>
        {
            ["accounts"] = async args =>
            {
                await using var accounts = await AccountHttp.BuildAsync(args);
                await accounts.RunAsync();
                return 0;
            },
            ["server"] = async args =>
            {
                await MatchHttp.RunAsync(args);
                return 0;
            },
            ["single"] = RunSingle,
        };

    private static readonly IReadOnlyCollection<(string Name, Func<string[], bool> Match)> Modes =
    [
        ("accounts", args => args.Contains("--accounts")),
        ("server", args => args.Contains("--server")),
    ];

    internal static string Mode(string[] args) =>
        Modes.Where(mode => mode.Match(args)).Select(mode => mode.Name).FirstOrDefault("single");

    private static async Task<int> RunSingle(string[] args)
    {
        var fileIndex = Array.IndexOf(args, "--file");
        var hasFile = fileIndex >= 0 && fileIndex + 1 < args.Length;
        var gameFile = GamePaths[hasFile](args, fileIndex + 1);
        return await GameRunners[hasFile && File.Exists(gameFile)](args, gameFile ?? string.Empty);
    }

    /// <summary>Путь к DSL-файлу: сразу после флага --file или null.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string[], int, string?>> GamePaths =
        new Dictionary<bool, Func<string[], int, string?>>
        {
            [true] = (args, pathIndex) => args[pathIndex],
            [false] = (_, _) => null,
        };

    private static readonly IReadOnlyDictionary<bool, Func<string[], string, Task<int>>> GameRunners =
        new Dictionary<bool, Func<string[], string, Task<int>>>
        {
            [true] = RunGame,
            [false] = (_, gameFile) => UsageExit(gameFile),
        };

    private static Task<int> UsageExit(string gameFile)
    {
        // Неверный запуск: без пути к файлу — usage, с путём — файл не найден.
        Console.Error.WriteLine(UsageMessages[gameFile.Length > 0](gameFile));
        return Task.FromResult(1);
    }

    private static readonly IReadOnlyDictionary<bool, Func<string, string>> UsageMessages =
        new Dictionary<bool, Func<string, string>>
        {
            [false] = _ => "Usage: GameEngine.Http --file <game-file> [--urls http://localhost:5099]",
            [true] = gameFile => $"Game file was not found: {gameFile}",
        };

    private static async Task<int> RunGame(string[] args, string gameFile)
    {
        var runtime = new GameHttpRuntime(Path.GetFileNameWithoutExtension(gameFile), File.ReadAllText(gameFile));

        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSingleton(runtime);

        var app = builder.Build();
        app.UseApiGuard();

        MapDashboard(app, gameId: Path.GetFileNameWithoutExtension(gameFile));
        OperationsHttp.MapOperationsEndpoints(app);
        AdminHttp.MapAdminEndpoints(app);
        // Фоновый насос: исполняет тики, пока игра Running; темп задаёт авто-тик.
        _ = SessionPump.Start(runtime, app.Lifetime.ApplicationStopping);
        await app.RunAsync();
        return 0;
    }

    private static void MapDashboard(WebApplication app, string gameId)
    {
        app.MapGet("/", () => Results.Text(DashboardPage.HtmlDashboard, "text/html; charset=utf-8"));
        app.MapGet("/arena", () => Results.Text(ArenaPage.HtmlArena, "text/html; charset=utf-8"));
        app.MapGet("/favicon.ico", () => Results.NoContent());

        app.MapGet("/api/health", (GameHttpRuntime game) => Results.Ok(new { status = "ok", game = gameId }));

        app.MapGet("/api/state", (GameHttpRuntime game) => Results.Ok(game.State()));

        // Лента событий после индекса: арена докачивает только новое.
        app.MapGet("/api/events", (GameHttpRuntime game, int after) => Results.Ok(game.Events(after)));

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
                return RuleAddResults[game.AddRule(rule.ToSpec())](rule);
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
    }

    /// <summary>Добавление правила: дубль имени — 409, успех — 200.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<RuleSpecDto, IResult>> RuleAddResults =
        new Dictionary<bool, Func<RuleSpecDto, IResult>>
        {
            [true] = rule => Results.Ok(new { added = true, rule = rule.Name }),
            [false] = rule => Results.Conflict(new { error = $"Rule '{rule.Name}' already exists." }),
        };
}
