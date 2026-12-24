using System.Net;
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

public record ResetPasswordCommand(
    string ConfirmationToken,
    string NewPassword)
    : IRequest<ApiResponse<bool>>;

public class ResetPasswordHandler(
    UserManager<User> userManager,
    ISessionService sessionService,
    ILogger<ResetPasswordHandler> logger)
    : IRequestHandler<ResetPasswordCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(ResetPasswordCommand request, CancellationToken cancellationToken)
    {
        var token = ConfirmationToken.Normalize(request.ConfirmationToken);
        var user = await userManager.Users
            .Where(u => u.SecureToken == token)
            .FirstOrDefaultAsync(cancellationToken: cancellationToken);
        
        if (user == null)
        {
            logger.LogError("User with email does not exist");
            return ApiResponse<bool>.Failure("User not found", 404);
        }

        var result = await userManager.ResetPasswordAsync(user, token, request.NewPassword);
        
        if (!result.Succeeded)
        {
            var errors = result.Errors.Select(e => e.Description).ToList();
            logger.LogError("Password reset of user {UserId} failed, because {Errors}", user.Id,
                result.Errors.Select(e => e.Code).ToList());
            return ApiResponse<bool>.Failure("Reset Password failed", (int)HttpStatusCode.BadRequest, errors);
        }
        
        // Only the owner of the mailbox gets here, so an earlier lockout no longer protects anything
        if (await userManager.IsLockedOutAsync(user)) await userManager.SetLockoutEndDateAsync(user, null);
        await sessionService.RevokeAllAsync(user.Id);

        logger.LogInformation("User {UserId} reset the password", user.Id);
        return ApiResponse<bool>.SuccessResult(true);
    }
}