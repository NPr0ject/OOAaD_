using GameEngine.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace GameEngine.Http;

/// <summary>Параметры защиты HTTP-слоя: лимит тела и число одновременных запросов.</summary>
public sealed record ApiGuardOptions(long MaxBodyBytes = 1024 * 1024, int MaxConcurrentRequests = 64);

/// <summary>Ошибка HTTP-слоя с готовым статусом ответа.</summary>
public sealed class ApiRequestException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>
/// Единый контур обработки ошибок и ограничений запросов: JSON-ответ без
/// подробностей исключений, лимит размера тела, ограничение параллельных
/// запросов и заголовок Retry-After для временных отказов.
/// </summary>
public static class ApiGuardExtensions
{
    private static readonly IReadOnlyDictionary<bool, long> PathLimits = new Dictionary<bool, long>
    {
        [true] = 16 * 1024 * 1024,
        [false] = 1024 * 1024,
    };

    private static readonly IReadOnlyDictionary<bool, string> RetryAfterValues = new Dictionary<bool, string>
    {
        [true] = "1",
        [false] = string.Empty,
    };

    public static IApplicationBuilder UseApiGuard(this IApplicationBuilder app, ApiGuardOptions? options = null)
    {
        var guard = options ?? new ApiGuardOptions();
        var slots = new SemaphoreSlim(guard.MaxConcurrentRequests, guard.MaxConcurrentRequests);
        app.Use(async (context, next) =>
        {
            try
            {
                await next();
            }
            catch (ApiRequestException error)
            {
                await WriteError(context, error.StatusCode, error.Message);
            }
            catch (BadHttpRequestException error)
            {
                await WriteError(context, error.StatusCode, "invalid request");
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"HTTP request failed: {error.Message}");
                await WriteError(context, StatusCodes.Status500InternalServerError, "internal server error");
            }
        });
        app.Use(async (context, next) =>
        {
            var restorePath = (context.Request.Path.Value ?? string.Empty)
                .StartsWith("/api/admin/restore", StringComparison.Ordinal);
            var limit = PathLimits[restorePath];
            Require.That(context.Request.ContentLength is null || context.Request.ContentLength <= limit,
                () => new ApiRequestException(StatusCodes.Status413PayloadTooLarge, "request body is too large"));

            var acquired = await slots.WaitAsync(0);
            try
            {
                Require.That(acquired,
                    () => new ApiRequestException(StatusCodes.Status503ServiceUnavailable, "too many concurrent requests"));
                await next();
            }
            finally
            {
                _ = !acquired || Flow.Once(() => slots.Release());
            }
        });
        return app;
    }

    private static async Task WriteError(HttpContext context, int status, string message)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.Headers.RetryAfter = RetryAfterValues[status is 429 or 503];
        await context.Response.WriteAsJsonAsync(new { error = message });
    }
}
