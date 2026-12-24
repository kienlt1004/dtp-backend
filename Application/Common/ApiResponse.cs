using Domain.Common;
using Microsoft.Extensions.Logging;

namespace Application.Common;

/// <summary>Lets a pipeline behavior refuse a request without knowing the type of its data.</summary>
public interface IFailureResponse<out TSelf> where TSelf : IFailureResponse<TSelf>
{
    static abstract TSelf Failure(string message, int statusCode = 400, List<string>? errors = null);
}

public class ApiResponse<T> : IFailureResponse<ApiResponse<T>>
{
    public bool Success { get; init; }
    public string? Message { get; init; }
    public T? Data { get; init; }
    public int StatusCode { get; init; }
    public List<string>? Errors { get; init; }

    private ApiResponse(bool success, string? message, T? data, int statusCode, List<string>? errors = null)
    {
        Success = success;
        Message = message;
        Data = success ? data : default;
        StatusCode = statusCode;
        Errors = errors ?? new List<string>();
    }

    public static ApiResponse<T> SuccessResult(T data, string message = "Success", int statusCode = 200) =>
        new(true, message, data, statusCode);

    public static ApiResponse<T> Failure(string message, int statusCode = 400, List<string>? errors = null) =>
        new(false, message, default, statusCode, errors);

    /// <summary>
    /// Returns business messages to the client. Anything else is logged and replaced by a generic message. The status is
    /// the same as when the exception is not caught, see <see cref="ExceptionExtensions.GetStatusCode"/>.
    /// </summary>
    public static ApiResponse<T> FromException(Exception exception, ILogger logger)
    {
        var error = exception.AsBusinessError();
        if (error is null) logger.LogError(exception, "Unexpected error, trace {TraceId}", ExceptionExtensions.CurrentTraceId);
        else if (error != exception) logger.LogWarning("The database refused a change with error {ErrorNumber}", exception.GetDatabaseErrorNumber());

        return Failure("An error occurred", error.GetStatusCode(), [error?.Message ?? ExceptionExtensions.GenericMessage]);
    }
}