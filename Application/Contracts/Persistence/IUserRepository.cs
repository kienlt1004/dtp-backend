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
    Task<IEnumerable<User>> GetAllAsync();
    Task<User?> GetUserDetailAsync(string userId, bool noTracking = true);
    Task<string> GetUserRole(string userId);
    Task<User> GetAdmin();
    Task<User> GetOperatorByCompanyId(Guid companyId);
}