using Application.Contracts;
using MediatR;

namespace Application.Common;

/// <summary>A command that only some users may send. It is checked before the validation, and answered with 403.</summary>
public interface IRestrictedRequest
{
    bool IsAllowedFor(IUserContextService user);
}

public class PermissionBehavior<TRequest, TResponse>(IUserContextService user) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRestrictedRequest
    where TResponse : IFailureResponse<TResponse>
{
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken) =>
        request.IsAllowedFor(user) ? next() : Task.FromResult(TResponse.Failure(CompanyAccess.ForbiddenMessage, 403));
}
