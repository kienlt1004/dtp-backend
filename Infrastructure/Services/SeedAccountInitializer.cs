using Application.Contracts.Authentication;
using Domain.Entities;
using Infrastructure.Contexts;
using Infrastructure.DataModelConfig;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

/// <summary>
/// The seeded admin and operator were created with a publicly known password. On startup, an account that still has
/// that password gets the configured one, or is locked by clearing its password hash (no password matches a null hash).
/// An account whose password was already changed is never touched. Safe to run repeatedly and on several instances.
/// </summary>
public class SeedAccountInitializer(
    DtpDbContext dbContext,
    UserManager<User> userManager,
    ISessionService sessionService,
    IConfiguration configuration,
    ILogger<SeedAccountInitializer> logger)
{
    public const string AdminPasswordKey = "Environment:SeedAdmin:Password";
    public const string OperatorPasswordKey = "Environment:SeedOperator:Password";

    public async Task SecureLegacyAccountsAsync()
    {
        await SecureAsync(LegacySeedAccounts.AdminId, LegacySeedAccounts.AdminPasswordHash, AdminPasswordKey);
        await SecureAsync(LegacySeedAccounts.OperatorId, LegacySeedAccounts.OperatorPasswordHash, OperatorPasswordKey);
    }

    private async Task SecureAsync(string userId, string legacyHash, string passwordKey)
    {
        var user = await dbContext.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId);
        if (user is null || (user.PasswordHash != null && user.PasswordHash != legacyHash)) return;

        var password = configuration[passwordKey];
        string? newHash = null;

        if (!string.IsNullOrWhiteSpace(password))
        {
            await EnsureAcceptableAsync(user, password, legacyHash, passwordKey);
            newHash = userManager.PasswordHasher.HashPassword(user, password);
        }

        if (newHash != user.PasswordHash)
        {
            var securityStamp = Guid.NewGuid().ToString();
            var concurrencyStamp = Guid.NewGuid().ToString();

            // The hash condition keeps this atomic when several instances start together
            await dbContext.Users
                .Where(x => x.Id == userId && (x.PasswordHash == null || x.PasswordHash == legacyHash))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.PasswordHash, newHash)
                    .SetProperty(x => x.SecurityStamp, securityStamp)
                    .SetProperty(x => x.ConcurrencyStamp, concurrencyStamp));

            // Drop sessions that may have been opened with the public password
            await sessionService.RevokeAllAsync(userId);
        }

        if (newHash is null)
        {
            logger.LogWarning(
                "Seeded account {UserName} is LOCKED because its default password is public. " +
                "Set {ConfigurationKey} and restart to give it a new password",
                user.UserName, passwordKey);
        }
        else
        {
            logger.LogInformation("Seeded account {UserName} now uses the password from {ConfigurationKey}",
                user.UserName, passwordKey);
        }
    }

    private async Task EnsureAcceptableAsync(User user, string password, string legacyHash, string passwordKey)
    {
        if (userManager.PasswordHasher.VerifyHashedPassword(user, legacyHash, password) !=
            PasswordVerificationResult.Failed)
        {
            throw new InvalidOperationException(
                $"Invalid configuration: {passwordKey} must not be the old default password.");
        }

        foreach (var validator in userManager.PasswordValidators)
        {
            var result = await validator.ValidateAsync(userManager, user, password);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Invalid configuration: {passwordKey} does not meet the password policy " +
                    $"({string.Join(", ", result.Errors.Select(e => e.Code))}).");
            }
        }
    }
}
