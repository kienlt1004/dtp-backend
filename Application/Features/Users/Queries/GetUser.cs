using Application.Common;
using Application.Contracts.Persistence;
using MediatR;

namespace Application.Features.Users.Queries;

public record GetUserQuery : IRequest<ApiResponse<IQueryable<UserDto>>>;

public class GetUserQueryHandler(IUserRepository userRepository)
    : IRequestHandler<GetUserQuery, ApiResponse<IQueryable<UserDto>>>
{
    public Task<ApiResponse<IQueryable<UserDto>>> Handle(GetUserQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(ApiResponse<IQueryable<UserDto>>.SuccessResult(userRepository.GetVisibleUsers()));
}
