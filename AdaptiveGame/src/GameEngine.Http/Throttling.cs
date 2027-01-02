using System.Collections.Concurrent;
using System.Globalization;
using GameEngine.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace GameEngine.Http;

/// <summary>Настройки дросселирования: ёмкость корзины, скорость пополнения, лимит записей и TTL.</summary>
public sealed record ThrottleOptions(
    int Capacity = 30,
    double RefillRate = 5,
    int MaxEntries = 10000,
    int EntryTtlSeconds = 3600);

/// <summary>Дроссель запросов: ключу соответствует своя корзина.</summary>
public interface IRequestThrottle
{
    /// <summary>Пытается списать один токен: успех — true, отказ — false и задержка до повтора в секундах.</summary>
    bool TryAcquire(string key, out double retryAfterSeconds);
}

/// <summary>
/// Классический алгоритм token bucket: у каждого ключа своя корзина ёмкости
/// <c>capacity</c>, которая пополняется со скоростью <c>refillRate</c> по
/// времени, а не по вызовам. Корзины неактивных ключей вытесняются лениво:
/// время от времени, при очередной попытке, записи старше десяти минут
/// удаляются — выделенный таймер не нужен.
/// </summary>
public sealed class TokenBucketThrottle : IRequestThrottle
{
    /// <summary>Корзина ключа: остаток токенов и момент последнего пополнения.</summary>
    private sealed class Bucket(double tokens)
    {
        public double Tokens = tokens;
        public long Timestamp = Environment.TickCount64;
        public long LastUsed = Environment.TickCount64;
    }

    private const int SweepInterval = 64;

    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private readonly int _capacity;
    private readonly double _refillRate;
    private readonly int _maxEntries;
    private readonly long _ttlMilliseconds;
    private long _attempts;
    private long _sequence;

    public TokenBucketThrottle(
        int capacity,
        double refillRate,
        int maxEntries = 10000,
        int entryTtlSeconds = 3600)
    {
        Require.That(capacity > 0, () => new ArgumentOutOfRangeException(nameof(capacity)));
        Require.That(double.IsFinite(refillRate) && refillRate > 0,
            () => new ArgumentOutOfRangeException(nameof(refillRate)));
        Require.That(maxEntries > 0, () => new ArgumentOutOfRangeException(nameof(maxEntries)));
        Require.That(entryTtlSeconds > 0, () => new ArgumentOutOfRangeException(nameof(entryTtlSeconds)));
        _capacity = capacity;
        _refillRate = refillRate;
        _maxEntries = maxEntries;
        _ttlMilliseconds = entryTtlSeconds * 1000L;
    }

    public bool TryAcquire(string key, out double retryAfterSeconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _ = Interlocked.Increment(ref _attempts) % SweepInterval == 0 && Flow.Once(Sweep);
        var bucket = _buckets.GetOrAdd(key, _ => new Bucket(_capacity));
        Volatile.Write(ref bucket.LastUsed, Interlocked.Increment(ref _sequence));
        _ = _buckets.Count <= _maxEntries || Flow.Once(EvictLeastRecent);
        lock (bucket)
        {
            var elapsed = (Environment.TickCount64 - bucket.Timestamp) / 1000.0;
            bucket.Tokens = Math.Min(_capacity, bucket.Tokens + Math.Max(0, elapsed) * _refillRate);
            bucket.Timestamp = Environment.TickCount64;

            // Списание токена без ветвления: allowed даёт 1.0 или 0.0.
            var allowed = bucket.Tokens >= 1.0;
            bucket.Tokens -= Convert.ToDouble(allowed);
            retryAfterSeconds = Math.Max(1, Math.Ceiling((1 - bucket.Tokens) / _refillRate));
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
                _ = now - pair.Value.Timestamp < _ttlMilliseconds ||
                    _buckets.TryRemove(new KeyValuePair<string, Bucket>(pair.Key, pair.Value));
            }
        }
    }

    /// <summary>LRU-вытеснение: при переполнении таблицы удаляется самая старая запись.</summary>
    private void EvictLeastRecent()
    {
        while (_buckets.Count > _maxEntries)
        {
            var oldest = _buckets
                .OrderBy(pair => Volatile.Read(ref pair.Value.LastUsed))
                .Select(pair => new KeyValuePair<string, Bucket>(pair.Key, pair.Value))
                .FirstOrDefault();
            _ = oldest.Key is null ||
                _buckets.TryRemove(oldest);
        }
    }
}

/// <summary>
/// Промежуточный слой дросселирования: неаутентифицированный запрос (ключ null)
/// проходит свободно, отклонённый получает 429 с заголовком Retry-After.
/// </summary>
public static class ThrottleMiddleware
{
    private static readonly IReadOnlyDictionary<bool, Func<HttpContext, Func<Task>, double, Task>> Outcomes =
        new Dictionary<bool, Func<HttpContext, Func<Task>, double, Task>>
        {
            [true] = (_, next, _) => next(),
            [false] = DenyAsync,
        };

    public static IApplicationBuilder UseRequestThrottle(this IApplicationBuilder app,
        Func<HttpContext, string?> keySelector, IRequestThrottle throttle) =>
        app.Use(async (context, next) =>
        {
            var key = keySelector(context);
            var retryAfterSeconds = 0.0;
            var allowed = key is null || throttle.TryAcquire(key, out retryAfterSeconds);
            await Outcomes[allowed](context, next, retryAfterSeconds);
        });

    /// <summary>Отказ: 429, Retry-After (целые секунды, с избытком) и тело с ошибкой.</summary>
    private static async Task DenyAsync(HttpContext context, Func<Task> _, double retryAfterSeconds)
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter =
            Math.Ceiling(retryAfterSeconds).ToString(CultureInfo.InvariantCulture);
        await context.Response.WriteAsJsonAsync(new { error = "too many requests" });
    }
}
