using System.Collections.Concurrent;
using System.Globalization;
using GameEngine.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace GameEngine.Http;

/// <summary>Настройки rate limiting: ёмкость корзины и скорость пополнения.</summary>
public sealed record RateLimitOptions(int Capacity = 30, double RefillPerSecond = 5);

/// <summary>Ограничитель частоты запросов: ключу соответствует своя корзина.</summary>
public interface IRateLimiter
{
    /// <summary>Пытается списать один токен: успех — true, отказ — false и Retry-After в секундах.</summary>
    bool TryAcquire(string key, out double retryAfterSeconds);
}

/// <summary>
/// Token bucket: у каждого ключа своя корзина ёмкости <c>capacity</c>, которая
/// пополняется со скоростью <c>refillPerSecond</c> по времени, а не по вызовам.
/// Корзины неактивных ключей вытесняются лениво: время от времени, при очередной
/// попытке, записи старше десяти минут удаляются — таймер не нужен.
/// </summary>
public sealed class TokenBucketRateLimiter : IRateLimiter
{
    /// <summary>Корзина ключа: остаток токенов и момент последнего пополнения.</summary>
    private sealed class Bucket(double tokens)
    {
        public double Tokens = tokens;
        public long Timestamp = Environment.TickCount64;
    }

    private const int SweepInterval = 64;

    /// <summary>Простой ключа, после которого корзина считается мусором (10 минут).</summary>
    private const long IdleMilliseconds = 10 * 60 * 1000;

    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private readonly int _capacity;
    private readonly double _refillPerSecond;
    private long _attempts;

    public TokenBucketRateLimiter(int capacity, double refillPerSecond)
    {
        Require.That(capacity > 0, () => new ArgumentOutOfRangeException(nameof(capacity)));
        Require.That(double.IsFinite(refillPerSecond) && refillPerSecond > 0,
            () => new ArgumentOutOfRangeException(nameof(refillPerSecond)));
        _capacity = capacity;
        _refillPerSecond = refillPerSecond;
    }

    public bool TryAcquire(string key, out double retryAfterSeconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _ = Interlocked.Increment(ref _attempts) % SweepInterval == 0 && Flow.Once(Sweep);
        var bucket = _buckets.GetOrAdd(key, _ => new Bucket(_capacity));
        lock (bucket)
        {
            var elapsed = (Environment.TickCount64 - bucket.Timestamp) / 1000.0;
            bucket.Tokens = Math.Min(_capacity, bucket.Tokens + Math.Max(0, elapsed) * _refillPerSecond);
            bucket.Timestamp = Environment.TickCount64;

            // Списание токена без ветвления: allowed даёт 1.0 или 0.0.
            var allowed = bucket.Tokens >= 1.0;
            bucket.Tokens -= Convert.ToDouble(allowed);
            retryAfterSeconds = Math.Max(1, Math.Ceiling((1 - bucket.Tokens) / _refillPerSecond));
            return allowed;
        }
    }

    /// <summary>Ленивая очистка: неактивные дольше TTL корзины удаляются целиком.</summary>
    private void Sweep()
    {
        var now = Environment.TickCount64;
        foreach (var pair in _buckets)
        {
            lock (pair.Value)
            {
                // Удаляем только если корзину не подменили свежей за время проверки.
                _ = now - pair.Value.Timestamp < IdleMilliseconds ||
                    _buckets.TryRemove(new KeyValuePair<string, Bucket>(pair.Key, pair.Value));
            }
        }
    }
}

/// <summary>
/// Middleware rate limiting: неаутентифицированный запрос (ключ null) проходит
/// без лимита, отклонённый получает 429 с заголовком Retry-After в секундах.
/// </summary>
public static class RateLimitMiddleware
{
    private static readonly IReadOnlyDictionary<bool, Func<HttpContext, Func<Task>, double, Task>> Outcomes =
        new Dictionary<bool, Func<HttpContext, Func<Task>, double, Task>>
        {
            [true] = (_, next, _) => next(),
            [false] = DenyAsync,
        };

    public static IApplicationBuilder UseRateLimit(this IApplicationBuilder app,
        Func<HttpContext, string?> keySelector, IRateLimiter limiter) =>
        app.Use(async (context, next) =>
        {
            var key = keySelector(context);
            var retryAfterSeconds = 0.0;
            var allowed = key is null || limiter.TryAcquire(key, out retryAfterSeconds);
            await Outcomes[allowed](context, next, retryAfterSeconds);
        });

    /// <summary>Отказ: 429, Retry-After (целые секунды, с избытком) и тело с ошибкой.</summary>
    private static async Task DenyAsync(HttpContext context, Func<Task> _, double retryAfterSeconds)
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter =
            Math.Ceiling(retryAfterSeconds).ToString(CultureInfo.InvariantCulture);
        await context.Response.WriteAsJsonAsync(new { error = "rate limit exceeded" });
    }
}
