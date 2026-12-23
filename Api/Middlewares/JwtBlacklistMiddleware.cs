using System.Security.Claims;
using Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.JsonWebTokens;
using JwtRegisteredClaimNames = System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames;

namespace Api.Middlewares;

/// <summary>
/// Runs after authentication, so it only reads claims of a token whose signature was checked.
/// </summary>
public class JwtBlacklistMiddleware(RequestDelegate next)
{
    private const string BearerPrefix = "Bearer ";

    public async Task Invoke(HttpContext context, SessionService sessionService)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            if (HasUnreadableToken(context.Request))
            {
                await RejectAsync(context, "Token is not valid.");
                return;
            }
        }
        else if (await IsRevokedAsync(context.User, sessionService))
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<IAuthorizeData>() is not null)
            {
                await RejectAsync(context, "Token has been revoked.");
                return;
            }

            // Public endpoints stay usable: clients often still send the old token when they log in again
            context.User = new ClaimsPrincipal(new ClaimsIdentity());
        }

        await next(context);
    }

    private static Task<bool> IsRevokedAsync(ClaimsPrincipal user, SessionService sessionService)
    {
        _ = long.TryParse(user.FindFirstValue(JwtTokenService.IssuedAtClaim), out var issuedAt);
        return sessionService.IsRevokedAsync(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty,
            user.FindFirstValue(JwtRegisteredClaimNames.Jti), issuedAt);
    }

    private static bool HasUnreadableToken(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase)) return false;

        var token = header[BearerPrefix.Length..].Trim();
        if (token.Length == 0) return false;

        try
        {
            _ = new JsonWebToken(token);
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static Task RejectAsync(HttpContext context, string message)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return context.Response.WriteAsync(message);
    }
}