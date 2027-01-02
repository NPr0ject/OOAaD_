using System.Text.Json;
using GameEngine.Serialization;
using GameEngine.Server;

namespace GameEngine.Http;

/// <summary>Запись снимка одной игры в админ-документе: снимок хранится строкой
/// JSON в формате <see cref="GameSnapshotSerializer"/>.</summary>
public sealed record AdminDumpGame(string MatchId, string Snapshot);

/// <summary>Документ dump/restore: снимки всех игр сервера одним документом.</summary>
public sealed record AdminDumpDocument(DateTimeOffset CreatedAtUtc, IReadOnlyList<AdminDumpGame> Games);

/// <summary>Итог восстановления одной игры: применена либо пропущена с причиной.</summary>
public sealed record AdminRestoreGame(string MatchId, bool Restored, string? Reason);

/// <summary>Итог restore: сколько игр восстановлено и сколько пропущено.</summary>
public sealed record AdminRestoreResult(int Restored, int Skipped, IReadOnlyList<AdminRestoreGame> Games);

/// <summary>Сводка админ-state: состояние сервера, воркеры и список игр с закреплением.</summary>
public sealed record AdminStateDocument(string ServerState, IReadOnlyList<AdminMatchInfo> Matches)
{
    /// <summary>Снимки воркеров пула (заполняются серверным режимом).</summary>
    public IReadOnlyList<WorkerSnapshot> Workers { get; init; } = Array.Empty<WorkerSnapshot>();

    /// <summary>Журнал завершённых переносов матчей (последние 100).</summary>
    public IReadOnlyList<MigrationJournalEntry> Migrations { get; init; } = Array.Empty<MigrationJournalEntry>();
}

/// <summary>Строка сводки по одной игре: идентификатор, воркер и краткое состояние.</summary>
public sealed record AdminMatchInfo(string Id, int Placement)
{
    public string? Status { get; init; }
    public int Tick { get; init; }
    public int QueueCount { get; init; }
    public bool AutoTick { get; init; }
}

/// <summary>
/// Админ-операции над всеми играми сервера: полный снимок, восстановление из
/// документа и сводка состояния. Работает в обоих режимах хостинга: серверном
/// (<see cref="MatchLifecycle"/>) и single (<see cref="GameHttpRuntime"/>);
/// восстановление из внешнего документа доступно только в серверном режиме —
/// у single-хостинга нет публичного API запуска из произвольного снимка.
/// </summary>
public static class AdminHttp
{
    /// <summary>Снимок всех игр одним документом: 200 с документом dump.</summary>
    public static IResult Dump(HttpContext http)
    {
        var lifecycle = http.RequestServices.GetService<MatchLifecycle>();
        return Dumps[lifecycle is not null](http, lifecycle);
    }

    /// <summary>Восстановление всех игр из документа dump: неизвестные и конфликтные
    /// матчи пропускаются с причиной, битый снимок — 400; пустое тело — 400.</summary>
    public static async Task<IResult> Restore(HttpContext http)
    {
        AdminDumpDocument? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<AdminDumpDocument>(
                http.Request.Body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            return Invalid(error.Message);
        }

        var lifecycle = http.RequestServices.GetService<MatchLifecycle>();
        return Restores[lifecycle is not null](lifecycle, request);
    }

    /// <summary>Сводка по серверу: состояние, список игр и закрепление за воркерами.</summary>
    public static IResult State(HttpContext http)
    {
        var lifecycle = http.RequestServices.GetService<MatchLifecycle>();
        return States[lifecycle is not null](http, lifecycle);
    }

    /// <summary>Регистрация админ-эндпоинтов: dump, restore и state.</summary>
    public static void MapAdminEndpoints(this WebApplication app, bool requireAuthorization = false)
    {
        var dump = app.MapPost("/api/admin/dump", Dump);
        var restore = app.MapPost("/api/admin/restore", (Delegate)Restore);
        var state = app.MapGet("/api/admin/state", State);
        var migrate = app.MapPost("/api/admin/matches/{matchId}/migrate", Migrate);
        var scale = app.MapPost("/api/admin/workers/scale", Scale);

        // Authenticated-режим: админ-операции только для вошедших аккаунтов;
        // локальный серверный режим без аккаунтов оставляет эндпоинты открытыми.
        AuthorizationAppliers[requireAuthorization](new[] { dump, restore, state, migrate, scale });
    }

    private static readonly IReadOnlyDictionary<bool, Action<RouteHandlerBuilder[]>> AuthorizationAppliers =
        new Dictionary<bool, Action<RouteHandlerBuilder[]>>
        {
            [false] = _ => { },
            [true] = builders =>
            {
                foreach (var builder in builders)
                {
                    builder.RequireAuthorization();
                }
            },
        };

    /// <summary>Перенос матча на другого воркера; 404/409/400 по итогу операции.</summary>
    public static IResult Migrate(string matchId, MigrateMatchRequest request, HttpContext http)
    {
        var lifecycle = http.RequestServices.GetService<MatchLifecycle>();
        return MigrationResults[lifecycle is not null](lifecycle, matchId, request.WorkerId);
    }

    private static IResult MigrateCore(MatchLifecycle? lifecycle, string matchId, int workerId) =>
        HandoffResults[lifecycle!.Migrate(matchId, workerId)](matchId, workerId, lifecycle);

    private static readonly IReadOnlyDictionary<bool, Func<MatchLifecycle?, string, int, IResult>> MigrationResults =
        new Dictionary<bool, Func<MatchLifecycle?, string, int, IResult>>
        {
            [false] = (_, _, _) => Unsupported!,
            [true] = MigrateCore,
        };

    private static readonly IReadOnlyDictionary<HandoffStatus, Func<string, int, MatchLifecycle, IResult>> HandoffResults =
        new Dictionary<HandoffStatus, Func<string, int, MatchLifecycle, IResult>>
        {
            [HandoffStatus.Moved] = (matchId, _, lifecycle) =>
                Results.Accepted($"/api/matches/{Uri.EscapeDataString(matchId)}",
                    new { matchId, placement = lifecycle.PlacementOf(matchId), status = "Migrating" }),
            [HandoffStatus.SameWorker] = (_, workerId, _) =>
                Results.Ok(new { workerId, status = "SameWorker" }),
            [HandoffStatus.NotFound] = (matchId, _, _) =>
                Results.NotFound(new { error = $"Match '{matchId}' was not found." }),
            [HandoffStatus.UnknownWorker] = (_, workerId, _) =>
                Results.BadRequest(new { error = $"Worker {workerId} does not exist." }),
            [HandoffStatus.NotRunning] = (_, _, _) =>
                Results.Conflict(new { error = "Server is not running." }),
            [HandoffStatus.Migrating] = (matchId, _, _) =>
                Results.Conflict(new { error = $"Match '{matchId}' is already migrating." }),
        };

    /// <summary>Изменение размера пула воркеров (увеличение/уменьшение числа потоков).</summary>
    public static IResult Scale(ScaleWorkersRequest request, HttpContext http)
    {
        var lifecycle = http.RequestServices.GetService<MatchLifecycle>();
        return ScaleResults[lifecycle is not null](lifecycle, request.Count);
    }

    private static readonly IReadOnlyDictionary<bool, Func<MatchLifecycle?, int, IResult>> ScaleResults =
        new Dictionary<bool, Func<MatchLifecycle?, int, IResult>>
        {
            [false] = (_, _) => Unsupported!,
            [true] = (lifecycle, count) => ScaleCounts![count > 0](
                lifecycle ?? throw new InvalidOperationException(), count),
        };

    private static readonly IReadOnlyDictionary<bool, Func<MatchLifecycle, int, IResult>> ScaleCounts =
        new Dictionary<bool, Func<MatchLifecycle, int, IResult>>
        {
            [true] = (lifecycle, count) => Results.Ok(new { workers = lifecycle.ScaleWorkers(count) }),
            [false] = (_, _) => Results.BadRequest(new { error = "Worker count must be positive." }),
        };

    /// <summary>Режим dump: серверный — снимок всех матчей, single — снимок единственной игры.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<HttpContext, MatchLifecycle?, IResult>> Dumps =
        new Dictionary<bool, Func<HttpContext, MatchLifecycle?, IResult>>
        {
            [true] = (_, lifecycle) => ServerDump(lifecycle!),
            [false] = SingleDump,
        };

    private static IResult ServerDump(MatchLifecycle lifecycle)
    {
        using (lifecycle.EnterMaintenance())
        {
            return Results.Ok(DumpDocument(lifecycle));
        }
    }

    /// <summary>Единый отказ admin-restore в single-режиме: публичного API запуска
    /// из произвольного снимка у single-хостинга нет.</summary>
    private static readonly IResult Unsupported = Results.Json(
        new { error = "admin restore is available in server hosting mode" }, statusCode: 501)!;

    /// <summary>Тело restore: пустой или нечитаемый документ — 400.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<MatchLifecycle, AdminDumpDocument?, IResult>> RestoreBodies =
        new Dictionary<bool, Func<MatchLifecycle, AdminDumpDocument?, IResult>>
        {
            [false] = (_, _) => Invalid("Empty or malformed admin restore document."),
            [true] = (lifecycle, request) => RestoreAll(lifecycle, request!.Games ?? []),
        };

    /// <summary>Режим restore: single-хостинг не восстанавливает внешние снимки — 501,
    /// серверный валидирует документ и восстанавливает каждую игру.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<MatchLifecycle?, AdminDumpDocument?, IResult>> Restores =
        new Dictionary<bool, Func<MatchLifecycle?, AdminDumpDocument?, IResult>>
        {
            [false] = (_, _) => Unsupported,
            [true] = (lifecycle, request) => RestoreBodies[request is not null](lifecycle!, request),
        };

    /// <summary>Режим state: серверный — состояние сервера и закрепление матчей,
    /// single — статус единственной игры.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<HttpContext, MatchLifecycle?, IResult>> States =
        new Dictionary<bool, Func<HttpContext, MatchLifecycle?, IResult>>
        {
            [true] = (_, lifecycle) => Results.Ok(ServerStateDocument(lifecycle!)),
            [false] = (http, _) => Results.Ok(SingleStateDocument(
                http.RequestServices.GetRequiredService<GameHttpRuntime>())),
        };

    private static IResult Invalid(string error) => Results.BadRequest(new { error });

    /// <summary>Серверный dump: снимок каждого прикреплённого матча строкой JSON.</summary>
    private static AdminDumpDocument DumpDocument(MatchLifecycle lifecycle) => new(DateTimeOffset.UtcNow,
        lifecycle.MatchIds
            .Select(id => (Id: id, Snapshot: lifecycle.Capture(id)))
            .Where(pair => pair.Snapshot is not null)
            .Select(pair => new AdminDumpGame(pair.Id, GameSnapshotSerializer.ToJson(pair.Snapshot!)))
            .ToArray());

    /// <summary>Single dump: снимок единственной игры, идентификатор — из состояния.</summary>
    private static IResult SingleDump(HttpContext http, MatchLifecycle? _) =>
        Results.Ok(SingleDocument(http.RequestServices.GetRequiredService<GameHttpRuntime>()));

    private static AdminDumpDocument SingleDocument(GameHttpRuntime game)
    {
        var state = game.State();
        return new AdminDumpDocument(DateTimeOffset.UtcNow,
            [new AdminDumpGame(state.GameId, game.SnapshotJson())]);
    }

    /// <summary>Серверный restore: каждая запись — RestartFrom; пропуск не прерывает
    /// операцию, счёт восстановленных и пропущенных игр возвращается документом.</summary>
    private static IResult RestoreAll(MatchLifecycle lifecycle, IEnumerable<AdminDumpGame> games)
    {
        try
        {
            using (lifecycle.EnterMaintenance())
            {
                var outcomes = games.Select(entry => RestoreOne(lifecycle, entry)).ToArray();
                return Results.Ok(new AdminRestoreResult(
                    outcomes.Count(outcome => outcome.Restored),
                    outcomes.Count(outcome => !outcome.Restored),
                    outcomes));
            }
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            return Invalid(error.Message);
        }
    }

    private static AdminRestoreGame RestoreOne(MatchLifecycle lifecycle, AdminDumpGame entry) =>
        RestartOutcomes[lifecycle.RestartFrom(
            entry.MatchId, GameSnapshotSerializer.FromJson(entry.Snapshot))](entry);

    /// <summary>Итог восстановления матча: успех либо пропуск с причиной.</summary>
    private static readonly IReadOnlyDictionary<RestartStatus, Func<AdminDumpGame, AdminRestoreGame>>
        RestartOutcomes = new Dictionary<RestartStatus, Func<AdminDumpGame, AdminRestoreGame>>
        {
            [RestartStatus.Restarted] = entry => new AdminRestoreGame(entry.MatchId, true, null),
            [RestartStatus.NotFound] = entry =>
                new AdminRestoreGame(entry.MatchId, false, "Match not found."),
            [RestartStatus.Conflict] = entry =>
                new AdminRestoreGame(entry.MatchId, false, "Restart refused: match is busy or server is closing."),
        };

    private static AdminStateDocument ServerStateDocument(MatchLifecycle lifecycle) => new(
        lifecycle.ServerState.ToString(),
        lifecycle.MatchIds
            .Select(id => lifecycle.Describe(id))
            .Where(state => state is not null)
            .Select(state => new AdminMatchInfo(state!.Id, state.Placement)
            {
                Status = state.Status,
                Tick = state.Tick,
                QueueCount = state.QueueCount,
                AutoTick = state.AutoTick,
            })
            .ToArray())
    {
        Workers = lifecycle.WorkerSnapshots(),
        Migrations = lifecycle.Migrations,
    };

    private static AdminStateDocument SingleStateDocument(GameHttpRuntime game)
    {
        var state = game.State();
        return new AdminStateDocument(state.Status.ToString(), [new AdminMatchInfo(state.GameId, 0)]);
    }
}
