using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Application.Common;
using Application.Contracts.Authentication;
using Application.Dtos;
using Domain.Common;
using Domain.Constants;
using Domain.Entities;
using Infrastructure.Contexts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure.Services;

public class AuthenticationService(
    UserManager<User> userManager,
    JwtTokenService jwtTokenService,
    SessionService sessionService,
    IServiceScopeFactory scopeFactory,
    IHttpContextAccessor httpContextAccessor)
    : IAuthenticationService
{
    // Also used for locked and inactive accounts, so the answer does not tell which one it is
    private const string InvalidCredentials = "Invalid username, email or password.";

    public async Task<string> RegisterAsync(RegistrationRequestDto request)
    {
        var user = new User(request.UserName, request.Email, request.Name, request.Address, request.PhoneNumber);

        var result = await userManager.CreateAsync(user, request.Password);

        if (!result.Succeeded)
        {
            var errorMessage = string.Join("; ", result.Errors.Select(e => e.Description));
            throw new BusinessException($"User creation failed: {errorMessage}");
        }

        await userManager.AddToRoleAsync(user, ApplicationRole.TOURIST);
        return user.Id;
    }

    public async Task<AccessTokenResponse> LoginAsync(LoginRequestDto request)
    {
        var user = await userManager.FindByNameAsync(request.UserNameOrPassword) ??
                   await userManager.FindByEmailAsync(request.UserNameOrPassword);
        if (user == null || await userManager.IsLockedOutAsync(user))
            throw new BusinessException(InvalidCredentials);

        if (!await userManager.CheckPasswordAsync(user, request.Password))
        {
            await RecordFailedLoginAsync(user.Id);
            throw new BusinessException(InvalidCredentials);
        }

        if (!await ClearFailedLoginsAsync(user.Id) || !user.IsActive)
            throw new BusinessException(InvalidCredentials);

        if (!user.EmailConfirmed)
            throw new BusinessException("Email is not confirmed.");

        return await jwtTokenService.GenerateTokens(user);
    }

    public async Task<AccessTokenResponse> RefreshTokenAsync(string refreshToken)
    {
        var userId = await sessionService.ConsumeRefreshTokenAsync(refreshToken)
                     ?? throw new BusinessException("Refresh token expired or invalid.");

        var user = await userManager.FindByIdAsync(userId);
        if (user is not { IsActive: true })
            throw new BusinessException("Refresh token expired or invalid.");

        await RevokeCurrentAccessTokenAsync(user.Id);

        return await jwtTokenService.GenerateTokens(user);
    }

    /// <summary>
    /// Uses the claims of the validated token, so an absent, expired or forged access token changes nothing.
    /// </summary>
    private async Task RevokeCurrentAccessTokenAsync(string userId)
    {
        var principal = httpContextAccessor.HttpContext?.User;
        if (principal?.FindFirstValue(ClaimTypes.NameIdentifier) != userId) return;

        var tokenId = principal.FindFirstValue(JwtRegisteredClaimNames.Jti);
        if (tokenId is null || !long.TryParse(principal.FindFirstValue(JwtRegisteredClaimNames.Exp), out var expiry))
            return;

        await sessionService.RevokeAccessTokenAsync(tokenId, DateTimeOffset.FromUnixTimeSeconds(expiry));
    }

    /// <summary>
    /// Counts in the database itself, outside the transaction of the request: parallel attempts are all counted, and
    /// a rolled back request does not undo it. Seeded accounts have the lockout turned off, so this also turns it on.
    /// </summary>
    private async Task RecordFailedLoginAsync(string userId)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<DtpDbContext>().Users;
        var lockout = userManager.Options.Lockout;

        await users.Where(x => x.Id == userId).ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.LockoutEnabled, true)
            .SetProperty(x => x.AccessFailedCount, x => x.AccessFailedCount + 1));

        DateTimeOffset? lockoutEnd = DateTimeOffset.UtcNow + lockout.DefaultLockoutTimeSpan;
        await users.Where(x => x.Id == userId && x.AccessFailedCount >= lockout.MaxFailedAccessAttempts)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.LockoutEnd, lockoutEnd)
                .SetProperty(x => x.AccessFailedCount, 0));
    }

    /// <summary>Returns false when parallel attempts locked the account in the meantime.</summary>
    private async Task<bool> ClearFailedLoginsAsync(string userId)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<DtpDbContext>().Users;

        var user = await users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId);
        if (user is null || (user.LockoutEnabled && user.LockoutEnd > DateTimeOffset.UtcNow)) return false;

        if (user.AccessFailedCount > 0)
        {
            await users.Where(x => x.Id == userId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.AccessFailedCount, 0));
        }

        return true;
    }

    public async Task<bool> LogoutAsync(string userId)
    {
        await sessionService.RemoveRefreshTokenAsync(userId);

        await RevokeCurrentAccessTokenAsync(userId);

        return true;
    }

    public async Task<string> GenerateConfirmUrl(string email, string confirmUrl, bool isReset = true)
    {
        var user = await GetUserByEmail(email);

        var token = await GenerateSecureToken(user, isReset);

        return ConfirmationToken.AppendTo(confirmUrl, token);
    }

    private async Task<string> GenerateSecureToken(User? user, bool isReset)
    {
        if (user is null)
            throw new ArgumentNullException(nameof(user), "User cannot be null.");

        string token = isReset
            ? await userManager.GeneratePasswordResetTokenAsync(user)
            : await userManager.GenerateEmailConfirmationTokenAsync(user);

        user.SecureToken = token;
        await userManager.UpdateAsync(user);
        return token;
    }

    private async Task<User?> GetUserByEmail(string userName) =>
            await userManager.Users
                .Where(x => x.Email == userName)
                .FirstOrDefaultAsync();
}