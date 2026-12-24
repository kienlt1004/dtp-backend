using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Extensions;
using Application.Features.Users.Queries;
using Domain.Common;
using Domain.Constants;
using Domain.Entities;
using Infrastructure.Contexts;
using Infrastructure.DataModelConfig;
using Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Repositories.Persistence;

public class UserRepository(
    DtpDbContext dtpDbContext,
    UserManager<User> userManager,
    IUserContextService userContextService)
    : IUserRepository
{
    public async Task<bool> InactiveUserAsync(User user)
    {
        user.Deactivate();
        return await SaveChangesIfNeededAsync();
    }

    public IQueryable<UserDto> GetVisibleUsers()
    {
        IQueryable<User> users = dtpDbContext.Users;
        var roles = dtpDbContext.UserRoles.Join(dtpDbContext.Roles, x => x.RoleId, x => x.Id,
            (userRole, role) => new { userRole.UserId, role.Name });

        if (!userContextService.IsAdminRole())
        {
            var currentCompanyId = userContextService.GetCompanyId();
            if (currentCompanyId is null) return Enumerable.Empty<UserDto>().AsQueryable();

            users = users.Where(user => user.CompanyId == currentCompanyId
                                        && roles.Any(role => role.UserId == user.Id && role.Name == ApplicationRole.MANAGER));
        }

        return users.Select(user => new UserDto
        {
            Id = user.Id,
            UserName = user.UserName ?? "N/A",
            Email = user.Email ?? "N/A",
            CompanyName = user.Company!.Name ?? "N/A",
            RoleName = roles.Where(role => role.UserId == user.Id).Select(role => role.Name).FirstOrDefault()!,
            IsActive = user.IsActive
        });
    }

    public async Task<User?> GetUserDetailAsync(string userId, bool noTracking) =>
        await dtpDbContext.Users
            .AsSplitQuery()
            .Include(x => x.Company)
            .Include(x => x.Wallet)
            .ApplyNoTracking(noTracking)
            .FirstOrDefaultAsync(x => x.Id == userId);

    public async Task<string> GetUserRole(string userId)
    {
        var user = await userManager.FindByIdAsync(userId);
        return (await userManager.GetRolesAsync(user)).FirstOrDefault();
    }

    public async Task<bool> IsLastActiveAdminAsync(string userId)
    {
        var activeAdmins = (await userManager.GetUsersInRoleAsync(ApplicationRole.ADMIN)).Where(x => x.IsActive).ToList();
        return activeAdmins.Count == 1 && activeAdmins[0].Id == userId;
    }

    public async Task<bool> IsEmailTakenAsync(string email, string exceptUserId)
    {
        var normalizedEmail = userManager.NormalizeEmail(email);
        return await dtpDbContext.Users.AnyAsync(x => x.NormalizedEmail == normalizedEmail && x.Id != exceptUserId);
    }

    public async Task<Guid> GetPoolWalletIdAsync()
    {
        var seededWalletId = await dtpDbContext.Wallets
            .Where(x => x.UserId == LegacySeedAccounts.AdminId)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync();

        return seededWalletId
               ?? await WalletsOfRole(ApplicationRole.ADMIN).Select(x => (Guid?)x.Id).FirstOrDefaultAsync()
               ?? throw new InvalidOperationException("There is no admin whose wallet can hold the money of the platform.");
    }

    public Task<Guid?> GetOperatorWalletIdAsync(Guid companyId) =>
        WalletsOfRole(ApplicationRole.OPERATOR)
            .Where(x => x.User.CompanyId == companyId && x.User.IsActive)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync();

    /// <summary>The oldest account first, so that a new account never changes who gets the money.</summary>
    private IQueryable<Wallet> WalletsOfRole(string role) =>
        from wallet in dtpDbContext.Wallets
        join userRole in dtpDbContext.UserRoles on wallet.UserId equals userRole.UserId
        join identityRole in dtpDbContext.Roles on userRole.RoleId equals identityRole.Id
        where identityRole.Name == role
        orderby wallet.User.CreatedAt, wallet.UserId
        select wallet;

    public async Task<string> CreateUserAsync(User user, string role, Guid companyId)
    {
        if (companyId != Guid.Empty)
        {
            user.AssignCompany(companyId);
        }

        var initialPassword = InitialPassword.Generate();
        var result = await userManager.CreateAsync(user, initialPassword);
        if (!result.Succeeded)
        {
            var errors = string.Join("; ", result.Errors.Select(e => e.Description));
            throw new BusinessException($"User creation failed: {errors}");
        }

        await AssignRole(user, role);
        return initialPassword;
    }

    public async Task<bool> UpdateProfileAsync(User user, string? newRole)
    {
        var result = await userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            var errors = string.Join("; ", result.Errors.Select(e => e.Description));
            throw new BusinessException($"Profile update failed: {errors}");
        }

        if (!string.IsNullOrEmpty(newRole))
        {
            await userManager.RemoveFromRolesAsync(user, await userManager.GetRolesAsync(user));
            await AssignRole(user, newRole);
        }

        return true;
    }

    private async Task AssignRole(User user, string role)
    {
        var currentRole = userContextService.GetCurrentUserRoles();
        
        if (currentRole.Contains(ApplicationRole.ADMIN) || currentRole.Contains(ApplicationRole.OPERATOR))
        {
            var roleToAssign = currentRole.Contains(ApplicationRole.ADMIN) ? role : ApplicationRole.MANAGER;
            await userManager.AddToRoleAsync(user, roleToAssign);
        }
    }

    private async Task<bool> SaveChangesIfNeededAsync()
    {
        var changes = await dtpDbContext.SaveChangesAsync();
        return changes > 0;
    }
}