using System.Text.Json;
using GameEngine.Serialization;
using GameEngine.Server;

namespace GameEngine.Http;

/// <summary>Запись снимка одной игры в админ-документе: снимок хранится строкой
/// JSON в формате <see cref="GameSnapshotSerializer"/>.</summary>
public sealed record AdminDumpGame(string MatchId, string Snapshot);

/// <summary>Документ dump/restore: снимки всех игр сервера одним документом
/// (порт админ-операций эталонного сервера).</summary>
public sealed record AdminDumpDocument(DateTimeOffset CreatedAtUtc, IReadOnlyList<AdminDumpGame> Games);

/// <summary>Итог восстановления одной игры: применена либо пропущена с причиной.</summary>
public sealed record AdminRestoreGame(string MatchId, bool Restored, string? Reason);

/// <summary>Итог restore: сколько игр восстановлено и сколько пропущено.</summary>
public sealed record AdminRestoreResult(int Restored, int Skipped, IReadOnlyList<AdminRestoreGame> Games);

/// <summary>Сводка админ-state: состояние сервера и список игр с закреплением за воркерами.</summary>
public sealed record AdminStateDocument(string ServerState, IReadOnlyList<AdminMatchInfo> Matches);

/// <summary>Строка сводки по одной игре: идентификатор и номер воркера (-1, если матч снят).</summary>
public sealed record AdminMatchInfo(string Id, int Placement);

/// <summary>
/// Админ-операции над всеми играми сервера (dump/restore/state — порт эталонного
/// сервера). Работает в обоих режимах хостинга: серверном (<see cref="MatchLifecycle"/>)
/// и single (<see cref="GameHttpRuntime"/>); восстановление из внешнего документа
/// доступно только в серверном режиме — у single-хостинга нет публичного API
/// запуска из произвольного снимка.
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

        // Authenticated-режим: админ-операции только для вошедших аккаунтов;
        // локальный серверный режим без аккаунтов оставляет эндпоинты открытыми.
        if (requireAuthorization)
        {
            dump.RequireAuthorization();
            restore.RequireAuthorization();
            state.RequireAuthorization();
        }
    }

    /// <summary>Режим dump: серверный — снимок всех матчей, single — снимок единственной игры.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<HttpContext, MatchLifecycle?, IResult>> Dumps =
        new Dictionary<bool, Func<HttpContext, MatchLifecycle?, IResult>>
        {
            [true] = (_, lifecycle) => Results.Ok(DumpDocument(lifecycle!)),
            [false] = SingleDump,
        };

    /// <summary>Единый отказ admin-restore в single-режиме: публичного API запуска
    /// из произвольного снимка у single-хостинга нет.</summary>
    private static readonly IResult Unsupported = Results.Json(
        new { error = "admin restore is available in server hosting mode" }, statusCode: 501);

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
            var outcomes = games.Select(entry => RestoreOne(lifecycle, entry)).ToArray();
            return Results.Ok(new AdminRestoreResult(
                outcomes.Count(outcome => outcome.Restored),
                outcomes.Count(outcome => !outcome.Restored),
                outcomes));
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
            .Select(id => new AdminMatchInfo(id, lifecycle.PlacementOf(id)))
            .ToArray());

    private static AdminStateDocument SingleStateDocument(GameHttpRuntime game)
    {
        var state = game.State();
        return new AdminStateDocument(state.Status.ToString(), [new AdminMatchInfo(state.GameId, 0)]);
    }
}
