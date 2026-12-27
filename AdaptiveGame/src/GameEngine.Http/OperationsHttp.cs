using GameEngine.Abstractions;
using GameEngine.Runtime;
using GameEngine.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace GameEngine.Http;

/// <summary>Тело запроса включения автотика: интервал между тиками в миллисекундах.</summary>
public sealed record AutoTickRequest(int IntervalMs);

/// <summary>
/// Эксплуатационные конечные точки: /healthz (живость процесса), /readyz
/// (готовность принимать команды) и управление автотиком в single-режиме.
/// </summary>
public static class OperationsHttp
{
    /// <summary>Автотик недоступен: текущий режим хостинга его не поддерживает.</summary>
    private static readonly IResult AutoTickUnavailable = Results.Json(
        new { error = "auto-tick is not available in this hosting mode" },
        statusCode: StatusCodes.Status501NotImplemented);

    /// <summary>Готовность хостинга: Running у сервера матчей либо у сессии single-режима.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<MatchLifecycle?, GameHttpRuntime?, bool>>
        ReadinessSources = new Dictionary<bool, Func<MatchLifecycle?, GameHttpRuntime?, bool>>
        {
            [true] = (lifecycle, _) => lifecycle!.ServerState == ServerState.Running,
            [false] = (_, runtime) => runtime?.State().Status == GameStatus.Running,
        };

    /// <summary>Ответ /readyz: готов — 200, не готов — 503.</summary>
    private static readonly IReadOnlyDictionary<bool, IResult> ReadyStates =
        new Dictionary<bool, IResult>
        {
            [true] = Results.Ok(new { status = "ok" }),
            [false] = Results.Json(new { status = "not-ready" }, statusCode: 503),
        };

    /// <summary>POST /api/auto-tick: в single-режиме — включение, иначе 501.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<HttpContext, AutoTickRequest, IResult>>
        AutoTickHosts = new Dictionary<bool, Func<HttpContext, AutoTickRequest, IResult>>
        {
            [false] = (_, _) => AutoTickUnavailable,
            [true] = EnableAutoTick,
        };

    /// <summary>Валидация интервала автотика: положительный — старт, прочее — 400.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<GameHttpRuntime, AutoTickRequest, IResult>>
        AutoTickIntervals = new Dictionary<bool, Func<GameHttpRuntime, AutoTickRequest, IResult>>
        {
            [false] = (_, _) => Results.BadRequest(new { error = "intervalMs must be positive." }),
            [true] = StartAutoTick,
        };

    /// <summary>POST /api/auto-tick/stop: в single-режиме — остановка, иначе 501.</summary>
    private static readonly IReadOnlyDictionary<bool, Func<HttpContext, IResult>>
        AutoTickStopHosts = new Dictionary<bool, Func<HttpContext, IResult>>
        {
            [false] = _ => AutoTickUnavailable,
            [true] = http =>
            {
                http.RequestServices.GetRequiredService<GameHttpRuntime>().Session.DisableAutoTick();
                return Results.Ok(new { enabled = false });
            },
        };

    public static void MapOperationsEndpoints(this WebApplication app)
    {
        app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));
        app.MapGet("/readyz", (HttpContext http) => ReadyStates[IsReady(http.RequestServices)]);
        app.MapPost("/api/auto-tick", (HttpContext http, AutoTickRequest request) =>
            AutoTickHosts[http.RequestServices.GetService<GameHttpRuntime>() is not null](http, request));
        app.MapPost("/api/auto-tick/stop", (HttpContext http) =>
            AutoTickStopHosts[http.RequestServices.GetService<GameHttpRuntime>() is not null](http));
    }

    /// <summary>Приоритет проверки: серверный режим (MatchLifecycle), затем single-режим.</summary>
    private static bool IsReady(IServiceProvider services)
    {
        var lifecycle = services.GetService<MatchLifecycle>();
        return ReadinessSources[lifecycle is not null](lifecycle, services.GetService<GameHttpRuntime>());
    }

    private static IResult EnableAutoTick(HttpContext http, AutoTickRequest request) =>
        AutoTickIntervals[request.IntervalMs > 0](
            http.RequestServices.GetRequiredService<GameHttpRuntime>(), request);

    private static IResult StartAutoTick(GameHttpRuntime game, AutoTickRequest request)
    {
        // Повторное включение не ошибка: таймер перезапускается с новым интервалом.
        _ = game.Session.IsAutoTickEnabled && Flow.Once(game.Session.DisableAutoTick);
        game.Session.EnableAutoTick(TimeSpan.FromMilliseconds(request.IntervalMs));
        return Results.Ok(new { enabled = true, request.IntervalMs });
    }
}
