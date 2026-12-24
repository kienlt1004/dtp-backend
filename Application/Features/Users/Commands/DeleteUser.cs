using Application.Common;
using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Contracts.Persistence;
using Domain.Constants;
using Domain.Entities;
using MediatR;

namespace Application.Features.Users.Commands;

public record DeleteUserCommand(string UserId) : IRequest<ApiResponse<bool>>;

public class DeleteUserCommandHandler(
    IUserRepository userRepository,
    IUserContextService userContextService,
    ISessionService sessionService)
    : IRequestHandler<DeleteUserCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(DeleteUserCommand request, CancellationToken cancellationToken)
    {
        var user = await userRepository.GetUserDetailAsync(request.UserId, false);

        if (!await CanDeactivateAsync(user, request.UserId))
            return ApiResponse<bool>.Failure(CompanyAccess.ForbiddenMessage, 403);

        if (user is null)
            return ApiResponse<bool>.Failure("User not found", 404);

        if (await userRepository.IsLastActiveAdminAsync(user.Id))
            return ApiResponse<bool>.Failure("The last active admin cannot be deactivated");

        await userRepository.InactiveUserAsync(user);
        await sessionService.RevokeAllAsync(user.Id);

        return ApiResponse<bool>.SuccessResult(true);
    }

    private async Task<bool> CanDeactivateAsync(User? user, string userId)
    {
        if (userContextService.IsAdminRole() || userContextService.GetCurrentUserId() == userId) return true;

        return user?.CompanyId is not null
               && userContextService.IsOperatorRole()
               && userContextService.CanAccessCompany(user.CompanyId)
               && await userRepository.GetUserRole(user.Id) == ApplicationRole.MANAGER;
    }
}