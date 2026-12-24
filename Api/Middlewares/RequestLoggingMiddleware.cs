using System.Diagnostics;
using Api.Extensions;
using Application.Common;

namespace Api.Middlewares;

/// <summary>
/// Writes one line per request, and adds the trace id to everything that is logged meanwhile. It has the route template
/// instead of the address: query strings can hold tokens, and paths the data of a user.
/// </summary>
public class RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        // The same id that error answers contain
        var traceId = ExceptionExtensions.CurrentTraceId ?? context.TraceIdentifier;
        using var _ = logger.BeginScope(new Dictionary<string, object> { ["TraceId"] = traceId });
        var start = Stopwatch.GetTimestamp();
        var failed = true;
        try
        {
            await next(context);
            failed = false;
        }
        finally
        {
            // Probes come every few seconds
            var level = context.Request.Path.StartsWithSegments(HealthCheckExtensions.PathPrefix)
                ? LogLevel.Debug
                : LogLevel.Information;
            logger.Log(level, "{Method} {Route} answered {StatusCode} in {ElapsedMilliseconds} ms",
                context.Request.Method,
                (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "(no route)",
                failed && !context.Response.HasStarted ? StatusCodes.Status500InternalServerError : context.Response.StatusCode,
                Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 1));
        }
    }
}
