using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Extensions;
using Domain.Common;
using Domain.Constants;
using Domain.Entities;
using Infrastructure.Contexts;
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

    public async Task<IEnumerable<User>> GetAllAsync()
    {
        IQueryable<User> query = dtpDbContext.Users
            .AsSplitQuery()
            .Include(x => x.Company)
            .Include(x => x.Wallet)
            .AsNoTracking();

        if (userContextService.IsAdminRole()) return await query.ToListAsync();
        
        var currentCompanyId = userContextService.GetCompanyId();
        if (currentCompanyId is null) return [];

        var users = await query.ToListAsync();
        return users.Where(user => user.CompanyId == currentCompanyId &&
                                   userManager.IsInRoleAsync(user, ApplicationRole.MANAGER).Result);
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

    public async Task<User> GetAdmin()
    {
        var usersInRole = await userManager.GetUsersInRoleAsync(ApplicationRole.ADMIN);

        var user = usersInRole.FirstOrDefault();

        if (user != null)
        {
            await userManager.Users.Include(x => x.Wallet).FirstOrDefaultAsync(u => u.Id == user.Id);
        }

        return user!;
    }

    public async Task<User> GetOperatorByCompanyId(Guid companyId)
    {
        var usersInRole = await userManager.GetUsersInRoleAsync(ApplicationRole.OPERATOR);

        var user = usersInRole.FirstOrDefault(x => x.CompanyId == companyId);

        if (user != null)
        {
            await userManager.Users.Include(x => x.Wallet)
                .Include(x=> x.Company)
                .FirstOrDefaultAsync(u => u.Id == user.Id && u.CompanyId == companyId);
        }

        return user!;
    }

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