using System.Net;
using Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace Api.Middlewares;

public class ErrorHandlingMiddleware(
    RequestDelegate next,
    ILogger<ErrorHandlingMiddleware> logger,
    IHostEnvironment environment)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            if (context.Response.HasStarted) throw;

            await HandleExceptionAsync(context, ex);
        }
    }
    
    private async Task HandleExceptionAsync(HttpContext httpContext, Exception exception)
    {
        var error = exception.AsBusinessError();
        var traceId = ExceptionExtensions.CurrentTraceId ?? httpContext.TraceIdentifier;
        if (error is null)
        {
            logger.LogError(exception, "Unhandled exception for {Method} {Path}, trace {TraceId}",
                httpContext.Request.Method, httpContext.Request.Path, traceId);
        }
        else if (error != exception)
        {
            logger.LogWarning("The database refused a change of {Method} {Path} with error {ErrorNumber}, trace {TraceId}",
                httpContext.Request.Method, httpContext.Request.Path, exception.GetDatabaseErrorNumber(), traceId);
        }

        var showInternals = environment.IsDevelopment() && error is null;
        var problem = new ProblemDetails
        {
            Title = error?.Message ?? (showInternals ? exception.Message : ExceptionExtensions.GenericMessage),
            Status = exception is BadHttpRequestException badRequest ? badRequest.StatusCode : error.GetStatusCode(),
            Detail = showInternals ? exception.StackTrace : null,
            Type = error?.GetType().Name ?? nameof(HttpStatusCode.InternalServerError),
            Extensions = { ["traceId"] = traceId }
        };

        httpContext.Response.StatusCode = problem.Status.Value;
        await httpContext.Response.WriteAsJsonAsync(problem);
    }
}