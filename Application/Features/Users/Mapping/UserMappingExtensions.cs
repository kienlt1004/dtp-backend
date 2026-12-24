using Application.Features.Users.Queries;
using Domain.Entities;

namespace Application.Features.Users.Mapping;

public static class UserMappingExtensions
{
    public static UserDetailDto MapToUserDetailDto(this User entity, string role) =>
        new(
            entity.Id,
            entity.UserName,
            entity.Wallet.Balance,
            entity.Name,
            entity.Email,
            entity.PhoneNumber,
            entity.Address,
            entity.Company?.Name,
            entity.Company?.Id,
            role,
            entity.IsActive
        );
}