using Application.Common;
using Application.Contracts.Authentication;
using Application.Contracts.EventBus;
using Application.Messaging;
using Domain.Entities;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Users.Commands;

public record ConfirmEmailCommand(
    string ConfirmationToken)
    : IRequest<ApiResponse<bool>>;

public class ConfirmEmailHandler(
    UserManager<User> userManager,
    IEmailChangeService emailChangeService,
    ILogger<ConfirmEmailHandler> logger,
    IEventBus eventBus)
    : IRequestHandler<ConfirmEmailCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(ConfirmEmailCommand request, CancellationToken cancellationToken)
    {
        var token = ConfirmationToken.Normalize(request.ConfirmationToken);

        var emailChange = await emailChangeService.TakeAsync(token);
        if (emailChange is not null) return await ChangeEmailAsync(emailChange);

        var user = await userManager.Users
            .Where(u => u.SecureToken == token)
            .FirstOrDefaultAsync(cancellationToken: cancellationToken);
        
        if (user == null)
        {
            logger.LogError("User with email does not exist");
            return ApiResponse<bool>.Failure("User not found", 404);
        }
        var result = await userManager.ConfirmEmailAsync(user, token);
        
        if (!result.Succeeded)
        {
            logger.LogError("Email confirmation failed, because {Error}", 
                result.Errors.Select(e => e.Description).ToList());
            return ApiResponse<bool>.Failure("Email confirmation failed");
        }

        await eventBus.PublishAsync(new UserAuthenticated(user.Name, user.UserName ?? "N/A", user.Email ?? "N/A"),
            cancellationToken);
        
        logger.LogInformation("User {Email} email confirmation result: {Result}", user.Email, result.Succeeded);
        return ApiResponse<bool>.SuccessResult(true);
    }

    private async Task<ApiResponse<bool>> ChangeEmailAsync(PendingEmailChange change)
    {
        var user = await userManager.FindByIdAsync(change.UserId);
        if (user is not { IsActive: true }) return ApiResponse<bool>.Failure("User not found", 404);

        // Identity checks again that no other account uses the address, and resets the confirmed flag
        var result = await userManager.SetEmailAsync(user, change.NewEmail);
        if (result.Succeeded)
        {
            user.EmailConfirmed = true;
            result = await userManager.UpdateAsync(user);
        }

        return result.Succeeded
            ? ApiResponse<bool>.SuccessResult(true)
            : ApiResponse<bool>.Failure("Email confirmation failed", 400,
                result.Errors.Select(e => e.Description).ToList());
    }
}