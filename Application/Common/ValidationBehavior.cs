using FluentValidation;
using MediatR;

namespace Application.Common;

/// <summary>
/// Runs the validators of a command before its handler. It only works for commands that answer with
/// <see cref="ApiResponse{T}"/>, a validator for any other command would never run.
/// </summary>
public class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
    where TResponse : IFailureResponse<TResponse>
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        foreach (var validator in validators)
        {
            var result = await validator.ValidateAsync(request, cancellationToken);
            errors.AddRange(result.Errors.Select(x => x.ErrorMessage));
        }

        return errors.Count == 0 ? await next() : TResponse.Failure("Validation failed", 400, errors);
    }
}
