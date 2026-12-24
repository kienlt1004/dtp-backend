using System.Net;
using Application.Common;
using Domain.Common;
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
        var isBusinessError = exception.IsBusinessError();
        if (!isBusinessError)
        {
            logger.LogError(exception, "Unhandled exception for {Method} {Path}",
                httpContext.Request.Method, httpContext.Request.Path);
        }

        var showInternals = environment.IsDevelopment();
        var title = isBusinessError || showInternals ? exception.Message : ExceptionExtensions.GenericMessage;
        ProblemDetails problem;

        switch (exception)
        {
            case AggregateException aggregateException:
                problem = new()
                {
                    Title = title,
                    Status = StatusCodes.Status403Forbidden,
                    Detail = showInternals ? aggregateException.InnerException?.Message : null,
                    Type = nameof(AggregateException)
                };
                break;
            case BadRequestException:
                problem = new()
                {
                    Title = title,
                    Status = StatusCodes.Status400BadRequest,
                    Type = nameof(BadRequestException)
                };
                break;
            default:
                problem = new ()
                {
                    Title = title,
                    Status = StatusCodes.Status404NotFound,
                    Detail = showInternals ? exception.StackTrace : null,
                    Type = nameof(HttpStatusCode.InternalServerError)
                };
                break;
        }

        httpContext.Response.StatusCode = problem.Status.Value;
        await httpContext.Response.WriteAsJsonAsync(problem);
    }
}