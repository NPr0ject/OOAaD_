using System.Net;
using GameEngine.Abstractions;
using GameEngine.Adapters;
using GameEngine.Commands;
using GameEngine.Dsl;
using GameEngine.Hosting;
using GameEngine.Policies.Collisions;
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
        // Эксплуатационная поверхность подключается на продакшен-пути; тесты
        // строят app через Build и мапят нужные группы сами.
        OperationsHttp.MapOperationsEndpoints(app);
        AdminHttp.MapAdminEndpoints(app);
        await app.RunAsync();
    }

    public static WebApplication Build(string[] args)
    {
        var app = CreateBuilder(args).Build();
        // Защита HTTP-слоя и дроссель команд: единый JSON ошибок, лимит тела,
        // ограничение параллельных запросов и per-player token bucket.
        app.UseApiGuard();
        app.UseRequestThrottle(CommandRateKey, new TokenBucketThrottle(120, 60,
            maxEntries: 10000, entryTtlSeconds: 3600));
        MapServerUi(app);
        MapMatches(app, requireAccount: false);
        return app;
    }

    /// <summary>Серверные страницы: арена матчей и панель наблюдаемости.</summary>
    private static void MapServerUi(WebApplication app)
    {
        app.MapGet("/", () => Results.Text(ServerPortalPage.HtmlPortal, "text/html; charset=utf-8"));
        app.MapGet("/arena", () => Results.Text(ServerPortalPage.HtmlPortal, "text/html; charset=utf-8"));
        app.MapGet("/admin", () => Results.Text(ServerAdminPage.HtmlAdmin, "text/html; charset=utf-8"));
        app.MapGet("/admin.html", () => Results.Text(ServerAdminPage.HtmlAdmin, "text/html; charset=utf-8"));
        app.MapGet("/favicon.ico", () => Results.NoContent());
    }

    /// <summary>Ключ дросселя: только POST .../commands, по игроку или адресу.</summary>
    private static string? CommandRateKey(HttpContext http)
    {
        var path = http.Request.Path.Value ?? string.Empty;
        var isCommand = http.Request.Method == HttpMethods.Post &&
            path.EndsWith("/commands", StringComparison.Ordinal);
        return CommandRateKeys[isCommand](http);
    }

    private static readonly IReadOnlyDictionary<bool, Func<HttpContext, string?>> CommandRateKeys =
        new Dictionary<bool, Func<HttpContext, string?>>
        {
            [false] = _ => null,
            [true] = http => http.Request.Headers["X-Player-Id"].FirstOrDefault()
                ?? http.User?.Identity?.Name
                ?? http.Connection.RemoteIpAddress?.ToString()
                ?? "local",
        };

    internal static WebApplicationBuilder CreateBuilder(string[] args, MatchmakingOptions? matchmaking = null)
    {
        Require.That(!args.Contains("--accounts"),
            () => new ArgumentException("Use AccountHttp.BuildAsync for authenticated matches."));
        var files = new List<string>();
        var hostArgs = new List<string>();
        var tokens = new Queue<string>(args);
        while (tokens.TryDequeue(out var token))
        {
            TokenHandlers.GetValueOrDefault(token, AddHostArgument)(token, tokens, files, hostArgs);
        }

        Require.That(files.Count > 0,
            () => new ArgumentException("Expected --file <game-file> in server mode."));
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
        MatchLists[requireAccount](app);
        var matches = app.MapGroup("/api/matches/{matchId}");
        var accountKey = new object();
        MatchAccountGuards.GetValueOrDefault(requireAccount)?.Invoke(app, matches, accountKey);
        matches.MapPost("/commands", (string matchId, MatchRequest request,
            HttpContext http, IMatchEndpoint endpoint) =>
            CommandHandlers[request.TryRead(out var command)](matchId, command,
                http.Items[accountKey] as string, endpoint));
        matches.MapGet("/commands/{sequence:long}", (string matchId, long sequence, IMatchEndpoint endpoint) =>
            HttpResponses.Found(endpoint.Find(matchId, sequence)));
        matches.MapPost("/restart", (string matchId, IMatchEndpoint endpoint) =>
            RestartResults[endpoint.Restart(matchId)]);
        matches.MapPost("/reset", (string matchId, MatchLifecycle lifecycle) =>
            RestartResults[lifecycle.Reset(matchId)]);
        matches.MapGet("", (string matchId, MatchLifecycle lifecycle) =>
            HttpResponses.Found(lifecycle.Describe(matchId)));
        matches.MapGet("/events", (string matchId, int? after, MatchLifecycle lifecycle) =>
            HttpResponses.Found(lifecycle.Events(matchId, after ?? -1)));
        matches.MapPost("/tick", (string matchId, MatchLifecycle lifecycle) =>
        {
            var result = lifecycle.Tick(matchId);
            return TickResults[result is not null](result!);
        });
        matches.MapPost("/simulation/start", (string matchId, int? intervalMs, MatchLifecycle lifecycle) =>
        {
            var interval = TimeSpan.FromMilliseconds(Math.Max(1, intervalMs ?? 100));
            var enabled = lifecycle.EnableAutoTick(matchId, interval);
            return SimulationStartResults[enabled](matchId, interval);
        });
        matches.MapPost("/simulation/stop", (string matchId, MatchLifecycle lifecycle) =>
            SimulationStopResults[lifecycle.DisableAutoTick(matchId)](matchId));
    }

    /// <summary>Список матчей: в account-режиме требует авторизации.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<WebApplication>> MatchLists =
        new Dictionary<bool, Action<WebApplication>>
        {
            [false] = app => app.MapGet("/api/matches",
                (MatchLifecycle lifecycle) => Results.Ok(lifecycle.Summaries())),
            [true] = app => app.MapGet("/api/matches",
                (MatchLifecycle lifecycle) => Results.Ok(lifecycle.Summaries())).RequireAuthorization(),
        };

    private static readonly IReadOnlyDictionary<bool, Func<TickResult, IResult>> TickResults =
        new Dictionary<bool, Func<TickResult, IResult>>
        {
            [false] = _ => Results.NotFound(),
            [true] = result => Results.Ok(new MatchTickView(
                result.CommandExecuted,
                result.Envelope?.Sequence,
                result.Envelope?.CommandKey,
                result.Error?.Message)),
        };

    private static readonly IReadOnlyDictionary<bool, Func<string, TimeSpan, IResult>> SimulationStartResults =
        new Dictionary<bool, Func<string, TimeSpan, IResult>>
        {
            [true] = (matchId, interval) => Results.Ok(new MatchSimulationView(
                matchId, true, Convert.ToInt32(interval.TotalMilliseconds))),
            [false] = (matchId, _) => Results.Conflict(new { error = $"Match '{matchId}' is not running." }),
        };

    private static readonly IReadOnlyDictionary<bool, Func<string, IResult>> SimulationStopResults =
        new Dictionary<bool, Func<string, IResult>>
        {
            [true] = matchId => Results.Ok(new MatchSimulationView(matchId, false, 0)),
            [false] = matchId => Results.NotFound(new { error = $"Match '{matchId}' was not found." }),
        };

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

        // Порт-онли биндинг без url недопустим: нужен явный loopback-адрес.
        Require.That(endpoints.Length > 0 || urls.Length > 0 ||
            (string.IsNullOrWhiteSpace(builder.Configuration["http_ports"]) &&
             string.IsNullOrWhiteSpace(builder.Configuration["https_ports"])),
            () => new ArgumentException("Server mode requires a loopback URL instead of a port-only binding."));
        foreach (var (url, index) in LocalUrlSets[(endpoints.Length == 0, urls.Length == 0)](urls)
                     .Select((url, index) => (url, index)))
        {
            kestrel[$"Endpoints:Local{index}:Url"] = url;
        }

        // Keep the validated Kestrel endpoints authoritative even if host settings reload.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [WebHostDefaults.PreferHostingUrlsKey] = "false"
        });
        builder.WebHost.ConfigureKestrel(options => options.Configure(kestrel, reloadOnChange: false));
    }

    private static void RequireLoopback(string? url) =>
        Require.That(IsLoopbackUrl(url),
            () => new ArgumentException("Server mode requires loopback URLs (localhost, 127.0.0.1, or [::1])."));

    private static bool IsLoopbackUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) && IsLoopbackAddress(url);

    private static bool IsLoopbackAddress(string url)
    {
        var address = BindingAddress.Parse(url);
        return (address.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
                address.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) &&
               string.IsNullOrEmpty(address.PathBase) &&
               (string.Equals(address.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                IPAddress.TryParse(address.Host, out var ip) && IPAddress.IsLoopback(ip));
    }

    private static void RequireAccountAccess(WebApplication app, RouteGroupBuilder matches, object accountKey)
    {
        matches.RequireAuthorization();
        matches.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var users = http.RequestServices.GetRequiredService<UserManager<IdentityUser>>();
            var account = await users.GetUserAsync(http.User);
            var lifecycle = http.RequestServices.GetRequiredService<MatchLifecycle>();
            var matchId = http.Request.RouteValues["matchId"] as string;
            var allowed = account is not null && matchId is not null && lifecycle.CanAccess(matchId, account.Id);
            return await MatchFilterOutcomes[allowed](context, next, accountKey, matchId!, account!);
        });
    }

    private static async Task<object?> AccessMatch(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next, object accountKey, string matchId, IdentityUser account)
    {
        context.HttpContext.Items[accountKey] = account.Id;
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }

    private static IResult Submit(string matchId, MatchCommand command, string? accountId, IMatchEndpoint endpoint)
    {
        var receipt = endpoint.Submit(matchId, command, accountId);
        return ReceiptResults[receipt is not null](matchId, receipt!);
    }

    /// <summary>Итог отправки команды: нет квитанции — 404.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string, MatchReceipt, IResult>> ReceiptResults =
        new Dictionary<bool, Func<string, MatchReceipt, IResult>>
        {
            [false] = (_, _) => Results.NotFound(),
            [true] = SubmitReceipt,
        };

    private static IResult SubmitReceipt(string matchId, MatchReceipt receipt) =>
        ReceiptStatuses[receipt.Status](matchId, receipt);

    /// <summary>Итог по статусу квитанции: приём — 202, отказ по валидности — 400,
    /// переполнение очереди — 429, прочие отказы — 409.</summary>
    private static readonly IReadOnlyDictionary<EnqueueStatus, Func<string, MatchReceipt, IResult>> ReceiptStatuses =
        new Dictionary<EnqueueStatus, Func<string, MatchReceipt, IResult>>
        {
            [EnqueueStatus.Accepted] = (matchId, receipt) => Results.Accepted(
                $"/api/matches/{Uri.EscapeDataString(matchId)}/commands/{receipt.Sequence}",
                new { status = receipt.Status.ToString(), receipt.Sequence }),
            [EnqueueStatus.RejectedInvalid] = (_, receipt) => Results.BadRequest(new
            {
                status = receipt.Status.ToString(),
                Sequence = receipt.Sequence,
                Error = receipt.Error
            }),
            [EnqueueStatus.RejectedQueueFull] = (_, receipt) => Results.Json(
                new { status = receipt.Status.ToString(), receipt.Sequence }, statusCode: 429),
            [EnqueueStatus.RejectedDuplicate] = ConflictReceipt,
            [EnqueueStatus.RejectedNotRunning] = ConflictReceipt,
            [EnqueueStatus.RejectedMigrating] = UnavailableReceipt,
            [EnqueueStatus.RejectedMaintenance] = UnavailableReceipt,
        };

    private static IResult UnavailableReceipt(string _, MatchReceipt receipt) =>
        Results.Json(new { status = receipt.Status.ToString(), receipt.Sequence }, statusCode: 503);

    private static MatchProfile Prepare(string path)
    {
        var compiled = new DslCompiler(ArenaPolicies.Bindings).CompileFile(path);
        var arena = compiled.ObjectCapabilities.Values.Any(keys =>
            keys.Keys.Contains("Fire") || keys.Keys.Contains("Pulse"));
        return new MatchProfile(compiled, arena);
    }

    /// <summary>Разбор ключей хоста: --file добавляет DSL-файл, --server игнорируется,
    /// прочие аргументы передаются хосту.</summary>
    private static readonly IReadOnlyDictionary<string, Action<string, Queue<string>, List<string>, List<string>>>
        TokenHandlers = new Dictionary<string, Action<string, Queue<string>, List<string>, List<string>>>
        {
            ["--file"] = (_, tokens, files, _) =>
            {
                Require.That(tokens.TryDequeue(out var path),
                    () => new ArgumentException("Expected a path after --file."));
                files.Add(path!);
            },
            ["--server"] = (_, _, _, _) => { },
        };

    private static void AddHostArgument(string token, Queue<string> _, List<string> __,
        List<string> hostArgs) => hostArgs.Add(token);

    /// <summary>Итог перезапуска матча: успех — 204, нет матча — 404, конфликт — 409.</summary>
    private static readonly IReadOnlyDictionary<RestartStatus, IResult> RestartResults =
        new Dictionary<RestartStatus, IResult>
        {
            [RestartStatus.Restarted] = Results.NoContent(),
            [RestartStatus.NotFound] = Results.NotFound(),
            [RestartStatus.Conflict] = Results.Conflict(),
        };

    private static IResult ConflictReceipt(string _, MatchReceipt receipt) =>
        Results.Conflict(new { status = receipt.Status.ToString(), receipt.Sequence });

    /// <summary>Аутентифицированный режим матчей: доступ только владельцу.</summary>
    private static readonly IReadOnlyDictionary<bool, Action<WebApplication, RouteGroupBuilder, object>>
        MatchAccountGuards = new Dictionary<bool, Action<WebApplication, RouteGroupBuilder, object>>
        {
            [true] = RequireAccountAccess,
        };

    /// <summary>Разбор команды: неверный JSON-тело — тот же ответ 400 с RejectedInvalid.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<string, MatchCommand, string?, IMatchEndpoint, IResult>>
        CommandHandlers = new Dictionary<bool, Func<string, MatchCommand, string?, IMatchEndpoint, IResult>>
        {
            [false] = (_, _, _, _) =>
                Results.BadRequest(new { status = "RejectedInvalid", error = "Invalid arguments." }),
            [true] = Submit,
        };

    /// <summary>Итог фильтра доступа: отказ — 404, допуск — продолжение конвейера.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<EndpointFilterInvocationContext,
        EndpointFilterDelegate, object, string, IdentityUser, Task<object?>>> MatchFilterOutcomes =
        new Dictionary<bool, Func<EndpointFilterInvocationContext, EndpointFilterDelegate, object, string,
            IdentityUser, Task<object?>>>
        {
            [false] = (_, _, _, _, _) => Task.FromResult<object?>(Results.NotFound()),
            [true] = AccessMatch,
        };

    /// <summary>Локальные биндинги Kestrel: явные endpoint'ы уже провалидированы — Local* не добавляем;
    /// без endpoint'ов используем заданные url, а при их отсутствии — локальный порт по умолчанию.</summary>
    private static readonly IReadOnlyDictionary<(bool, bool), Func<string[], string[]>> LocalUrlSets =
        new Dictionary<(bool, bool), Func<string[], string[]>>
        {
            [(false, false)] = urls => [],
            [(false, true)] = urls => [],
            [(true, false)] = urls => urls,
            [(true, true)] = _ => ["http://localhost:5000"],
        };

    private sealed record MatchProfile(CompiledGame Compiled, bool ArenaRules)
    {
        public GameDefinition Definition => Compiled.Definition;
        public GameBuilder Create(string id, IGameEventSink events) =>
            ArenaRuleModes[ArenaRules](new GameBuilder(id,
                AdapterFactoryBuilder.Create(typeof(MovementPolicies).Assembly), events)
                .WithCompiledGame(Compiled));

        private static readonly IReadOnlyDictionary<bool, Func<GameBuilder, GameBuilder>> ArenaRuleModes =
            new Dictionary<bool, Func<GameBuilder, GameBuilder>>
            {
                [true] = builder => builder
                    .WithRule(InertiaRule.Instance)
                    .WithRule(CollisionCheckRule.Instance)
                    .WithRule(ProjectileImpactRule.Instance)
                    .WithWinCondition("arena.last-team", LastTeamStanding.Instance),
                [false] = builder => builder,
            };
    }
}

/// <summary>Единый ответ «найдено или 404» для value-результатов конечных точек.</summary>
internal static class HttpResponses
{
    private static readonly IReadOnlyDictionary<bool, Func<object?, IResult>> Outcomes =
        new Dictionary<bool, Func<object?, IResult>>
        {
            [true] = value => Results.Ok(value),
            [false] = _ => Results.NotFound(),
        };

    internal static IResult Found(object? value) => Outcomes[value is not null](value);
}
