using Application.Common;
using Application.Contracts.Authentication;
using Application.Contracts.EventBus;
using Application.Messaging;
using Domain.Entities;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;

namespace Application.Features.Users.Commands;

public record ForgetPasswordCommand(
    string Email,
    string ConfirmUrl)
    : IConfirmUrlRequest;

public class ForgetPasswordValidator : AbstractValidator<ForgetPasswordCommand>
{
    public ForgetPasswordValidator()
    {
        RuleFor(x => x.Email)
            .EmailAddress()
            .NotEmpty()
            .WithMessage("Email is required and must be a valid email address");
    }
}

public class ForgetPasswordHandler(
    IAuthenticationService authenticationService,
    UserManager<User> userManager,
    IEventBus eventBus,
    ILogger<ForgetPasswordHandler> logger)
    : IRequestHandler<ForgetPasswordCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(ForgetPasswordCommand request, CancellationToken cancellationToken)
    {
        var validator = new ForgetPasswordValidator();
        var validationResult = await validator.ValidateAsync(request, cancellationToken);
        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.Select(e => e.ErrorMessage).ToList();
            return ApiResponse<bool>.Failure("Validation failed", 400, errors);
        }

        // The answer is the same in every case, so it cannot be used to find out who has an account
        try
        {
            var user = await userManager.FindByEmailAsync(request.Email);
            if (user is not { IsActive: true, Email: not null }) return ApiResponse<bool>.SuccessResult(true);

            await eventBus.PublishAsync(
                new PasswordForget(
                    user.Email,
                    await authenticationService.GenerateConfirmUrl(user.Email, request.ConfirmUrl)
                ),
                cancellationToken
            );

            logger.LogInformation("Published the password reset email for user {UserId}", user.Id);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The password reset email could not be sent");
        }

        return ApiResponse<bool>.SuccessResult(true);
    }
}