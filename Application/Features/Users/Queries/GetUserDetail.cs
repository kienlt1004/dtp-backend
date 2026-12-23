using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Features.Users.Mapping;
using Domain.Constants;
using Domain.Entities;
using MediatR;

namespace Application.Features.Users.Queries;

public record GetUserDetailQuery(string Id) : IRequest<ApiResponse<UserDetailDto>>;

public class GetUserDetailQueryHandler(IUserRepository userRepository, IUserContextService userContextService)
    : IRequestHandler<GetUserDetailQuery, ApiResponse<UserDetailDto>>
{
    public async Task<ApiResponse<UserDetailDto>> Handle(GetUserDetailQuery request,
        CancellationToken cancellationToken)
    {
        var result = await userRepository.GetUserDetailAsync(request.Id);

        if (!CanView(result, request.Id))
            return ApiResponse<UserDetailDto>.Failure(CompanyAccess.ForbiddenMessage, 403);

        if (result == null)
            return ApiResponse<UserDetailDto>.Failure("User not found", 404);

        var role = await userRepository.GetUserRole(request.Id);

        return ApiResponse<UserDetailDto>.SuccessResult(result.MapToUserDetailDto(role)
        );
    }

    private bool CanView(User? user, string userId)
    {
        if (userContextService.IsAdminRole() || userContextService.GetCurrentUserId() == userId) return true;

        var roles = userContextService.GetCurrentUserRoles();
        return user?.CompanyId is not null
               && (roles.Contains(ApplicationRole.OPERATOR) || roles.Contains(ApplicationRole.MANAGER))
               && userContextService.CanAccessCompany(user.CompanyId);
    }
}