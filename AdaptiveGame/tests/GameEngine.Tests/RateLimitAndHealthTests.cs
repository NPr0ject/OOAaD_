using System.Net;
using System.Net.Http.Json;
using GameEngine.Http;
using GameEngine.Runtime;
using GameEngine.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace GameEngine.Tests;

/// <summary>
/// Эксплуатационный HTTP-слой: token bucket rate limiter, /health и /ready,
/// автотик через /api/auto-tick. Полный Kestrel не нужен: локальные url на порт 0.
/// </summary>
public sealed class RateLimitAndHealthTests
{
    private const string Source = """
        game "HttpShips"
        team Team1
        object Ship {
            team: Team1
            property Position: Vector2 = (0, 0)
            property Fuel: Number = 100
        }
        command Movement(ship: Ship, delta: Vector2 = (1, 0)) {
            check ship.Fuel > 0
            ship.Position = ship.Position + delta
            ship.Fuel = ship.Fuel - 1
        }
        initial "ship-1": Ship
        capability "Movement" = Movement
        """;

    private static string FileFor(string profile) =>
        Path.Combine(AppContext.BaseDirectory, "games", $"movement-{profile}.game");

    [Fact]
    public void TokenBucket_allows_burst_then_throttles()
    {
        var limiter = new TokenBucketRateLimiter(capacity: 2, refillPerSecond: 1);
        Assert.True(limiter.TryAcquire("one", out _));
        Assert.True(limiter.TryAcquire("one", out _));

        Assert.False(limiter.TryAcquire("one", out var retryAfter));
        Assert.True(retryAfter >= 1, $"retryAfter = {retryAfter}");

        // Пополнение по времени: после секунды простоя токен снова доступен.
        Thread.Sleep(1100);
        Assert.True(limiter.TryAcquire("one", out _));
    }

    [Fact]
    public void TokenBucket_keys_are_independent()
    {
        var limiter = new TokenBucketRateLimiter(capacity: 1, refillPerSecond: 0.001);
        Assert.True(limiter.TryAcquire("first", out _));
        Assert.False(limiter.TryAcquire("first", out _));
        Assert.True(limiter.TryAcquire("second", out _));
        Assert.False(limiter.TryAcquire("second", out _));
    }

    [Fact]
    public async Task Health_is_always_ok_even_without_services()
    {
        await using var app = BuildOperations();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health")).StatusCode);
        // Ни MatchLifecycle, ни GameHttpRuntime: сервис не готов принимать команды.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("/ready")).StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public async Task Ready_endpoints_reflect_state()
    {
        // Single-режим: сессия запущена конструктором GameHttpRuntime.
        var runtime = new GameHttpRuntime("http-ships", Source);
        await using var app = BuildOperations(runtime);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/ready")).StatusCode);
        runtime.Stop();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("/ready")).StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public async Task Ready_follows_the_server_state_of_MatchLifecycle()
    {
        await using var app = MatchHttp.Build(["--server", "--file", FileFor("heading"),
            "--urls", "http://127.0.0.1:0"]);
        app.MapOperationsEndpoints();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/ready")).StatusCode);
        // Остановка сервера матчей: мягкий stop переводит ServerState в Stopped.
        app.Services.GetRequiredService<MatchLifecycle>().Dispose();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            if ((await http.GetAsync("/ready", timeout.Token)).StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                break;
            }

            await Task.Delay(50, timeout.Token);
        }

        await app.StopAsync();
    }

    [Fact]
    public async Task RateLimit_returns_429_with_retry_after()
    {
        var builder = WebApplication.CreateBuilder(["--urls", "http://127.0.0.1:0"]);
        var limiter = new TokenBucketRateLimiter(capacity: 1, refillPerSecond: 1);
        await using var app = builder.Build();
        app.UseRateLimit(context => context.Request.Query["k"].FirstOrDefault(), limiter);
        app.MapGet("/ping", () => Results.Ok(new { ok = true }));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/ping?k=one")).StatusCode);
        var denied = await http.GetAsync("/ping?k=one");
        Assert.Equal(HttpStatusCode.TooManyRequests, denied.StatusCode);
        Assert.Equal("1", denied.Headers.RetryAfter?.ToString());

        // Ключ null (нет query-параметра) проходит без лимита даже при пустой корзине.
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/ping")).StatusCode);

        await app.StopAsync();
    }

    [Fact]
    public async Task AutoTick_endpoint_starts_and_stops()
    {
        var runtime = new GameHttpRuntime("http-ships", Source);
        // Воркер single-режима: исполняет команды из очереди, свободный тик ничего не делает.
        using var pump = new TickPump(runtime);
        pump.Start();
        await using var app = BuildOperations(runtime);
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        Assert.Equal(HttpStatusCode.BadRequest,
            (await http.PostAsJsonAsync("/api/auto-tick", new AutoTickRequest(0))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await http.PostAsJsonAsync("/api/auto-tick", new AutoTickRequest(15))).StatusCode);

        // Автотик двигает игру: периодический источник ставит маркер-команды,
        // воркер исполняет их, тик растёт без ручных /api/tick.
        var before = runtime.State().Tick;
        Assert.True(SpinWait.SpinUntil(() => runtime.State().Tick > before, TimeSpan.FromSeconds(5)),
            "auto tick did not advance the game");

        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync("/api/auto-tick/stop", null)).StatusCode);
        SpinWait.SpinUntil(() => runtime.Session.Queue.Count == 0, TimeSpan.FromSeconds(5));
        Thread.Sleep(50);
        var frozen = runtime.State().Tick;
        Assert.False(SpinWait.SpinUntil(() => runtime.State().Tick != frozen, TimeSpan.FromMilliseconds(300)),
            $"ticks continued after stop: {frozen} -> {runtime.State().Tick}");

        await app.StopAsync();
    }

    [Fact]
    public async Task AutoTick_without_GameHttpRuntime_is_not_available()
    {
        await using var app = BuildOperations();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var start = await http.PostAsJsonAsync("/api/auto-tick", new AutoTickRequest(15));
        Assert.Equal(HttpStatusCode.NotImplemented, start.StatusCode);
        Assert.Contains("hosting mode", await start.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotImplemented, (await http.PostAsync("/api/auto-tick/stop", null)).StatusCode);

        await app.StopAsync();
    }

    /// <summary>Минимальное приложение с operations-эндпоинтами и, опционально, single-игрой.</summary>
    private static WebApplication BuildOperations(GameHttpRuntime? runtime = null)
    {
        var builder = WebApplication.CreateBuilder(["--urls", "http://127.0.0.1:0"]);
        if (runtime is not null)
        {
            builder.Services.AddSingleton(runtime);
        }

        var app = builder.Build();
        app.MapOperationsEndpoints();
        if (runtime is not null)
        {
            app.MapGet("/api/state", (GameHttpRuntime game) => Results.Ok(game.State()));
        }

        return app;
    }

    /// <summary>
    /// Воркер single-режима в тесте: исполняет команды из очереди, как это делает
    /// GameServer в серверном режиме; без auto-tick очередь пуста и тик не растёт.
    /// </summary>
    private sealed class TickPump : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        private readonly GameHttpRuntime _runtime;
        private readonly Thread _thread;

        public TickPump(GameHttpRuntime runtime)
        {
            _runtime = runtime;
            _thread = new Thread(Run) { IsBackground = true };
        }

        public void Start() => _thread.Start();

        private void Run()
        {
            while (!_cancellation.IsCancellationRequested)
            {
                _runtime.Tick();
                Thread.Sleep(1);
            }
        }

        public void Dispose()
        {
            _cancellation.Cancel();
            _thread.Join(TimeSpan.FromSeconds(2));
            _cancellation.Dispose();
        }
    }
}
