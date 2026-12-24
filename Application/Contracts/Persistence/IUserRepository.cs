using Application.Features.Users.Queries;
using Domain.Entities;

namespace Application.Contracts.Persistence;

public interface IUserRepository
{
    /// <summary>Creates the user with a random password and returns that password.</summary>
    Task<string> CreateUserAsync(User user, string role, Guid companyId);
    /// <summary>Saves the profile and, when a role is given, makes it the only role of the user.</summary>
    Task<bool> UpdateProfileAsync(User user, string? newRole);
    Task<bool> IsLastActiveAdminAsync(string userId);
    Task<bool> IsEmailTakenAsync(string email, string exceptUserId);
    Task<bool> InactiveUserAsync(User user);
    /// <summary>Everyone for admins, the managers of their own company for others. The query runs when it is read.</summary>
    IQueryable<UserDto> GetVisibleUsers();
    Task<User?> GetUserDetailAsync(string userId, bool noTracking = true);
    Task<string> GetUserRole(string userId);
    /// <summary>
    /// The wallet that holds the money of the platform. It is always the one of the seeded admin account, because the
    /// money would be split if every admin could hold a part of it.
    /// </summary>
    Task<Guid> GetPoolWalletIdAsync();
    /// <summary>The wallet that receives the money of a company, or null when it has no active operator.</summary>
    Task<Guid?> GetOperatorWalletIdAsync(Guid companyId);
}