using MediatR;

namespace Application.Common;

/// <summary>A command that has a link mailed to someone. Its ConfirmUrl is checked before the handler runs.</summary>
public interface IConfirmUrlRequest : IRequest<ApiResponse<bool>>
{
    /// <summary>Null when the request does not need a link.</summary>
    string? ConfirmUrl { get; }
}

public class ConfirmUrlBehavior<TRequest, TResponse>(ConfirmUrlPolicy policy) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IConfirmUrlRequest
{
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        if (request.ConfirmUrl is null || policy.IsAllowed(request.ConfirmUrl)) return next();

        return Task.FromResult((TResponse)(object)ApiResponse<bool>.Failure(ConfirmUrlPolicy.RejectedMessage));
    }
}
