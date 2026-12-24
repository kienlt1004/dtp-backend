using Infrastructure.Contexts;

namespace Api.Middlewares;

/// <summary>
/// For endpoints that call another service, or that have to know that the data is saved before they answer. Their
/// handlers open transactions of their own.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public class NoRequestTransactionAttribute : Attribute;

public class TransactionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, UnitOfWork unitOfWork)
    {
        var isWrite = context.Request.Method == HttpMethods.Post ||
                      context.Request.Method == HttpMethods.Put ||
                      context.Request.Method == HttpMethods.Delete;

        if (!isWrite || context.GetEndpoint()?.Metadata.GetMetadata<NoRequestTransactionAttribute>() is not null)
        {
            await next(context);
            return;
        }

        await unitOfWork.ExecuteRequestAsync(async () =>
        {
            await next(context);

            // Handlers report a rejected request with a status code. Without this, entities they had already
            // changed before the rejection would still be saved.
            return context.Response.StatusCode < StatusCodes.Status400BadRequest;
        });
    }
}