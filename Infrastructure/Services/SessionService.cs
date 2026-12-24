using System.Security.Cryptography;
using System.Text;
using Application.Contracts.Authentication;
using Domain.Constants;
using Infrastructure.Common.Settings;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

namespace Infrastructure.Services;

/// <summary>
/// Keeps the session state in Redis. A user has one refresh token at a time. Only its hash is stored, under a key
/// that contains the user id, and the token starts with that id, so no key scan is needed to find it.
/// </summary>
public class SessionService(IConnectionMultiplexer redis, IOptions<JwtSettings> jwtSettings) : ISessionService
{
    // PCALL because keys written by older versions have another type. Those tokens simply do not match.
    private const string ConsumeScript =
        """
        if redis.pcall('GET', KEYS[1]) == ARGV[1] then
            return redis.call('DEL', KEYS[1])
        end
        return 0
        """;

    private readonly IDatabase _redis = redis.GetDatabase();
    private readonly JwtSettings _jwtSettings = jwtSettings.Value;

    // JwtBearer accepts a token for this long after it expired
    private TimeSpan AccessTokenLifetime => TimeSpan.FromMinutes(_jwtSettings.AccessTokenExpirationMinutes)
                                            + TokenValidationParameters.DefaultClockSkew;

    public async Task<string> CreateRefreshTokenAsync(string userId)
    {
        var token = $"{userId}.{Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(64))}";
        await _redis.StringSetAsync(RefreshKey(userId), Hash(token),
            TimeSpan.FromDays(_jwtSettings.RefreshTokenExpirationDays));
        return token;
    }

    /// <summary>Removes the token and returns its user, or null when it is not the current one. Atomic.</summary>
    public async Task<string?> ConsumeRefreshTokenAsync(string token)
    {
        var separator = token.LastIndexOf('.');
        if (separator <= 0) return null;

        var userId = token[..separator];
        var removed = (long)await _redis.ScriptEvaluateAsync(ConsumeScript, [RefreshKey(userId)], [Hash(token)]);
        return removed == 1 ? userId : null;
    }

    public Task RemoveRefreshTokenAsync(string userId) => _redis.KeyDeleteAsync(RefreshKey(userId));

    public async Task RevokeAllAsync(string userId)
    {
        await _redis.StringSetAsync(RevokedKey(userId), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            AccessTokenLifetime);
        await _redis.KeyDeleteAsync([RefreshKey(userId), EmailChangeService.UserKey(userId)]);
    }

    /// <summary>
    /// The issue time for a new access token, in milliseconds because "iat" only has whole seconds. It is always later
    /// than the last revocation, so logging in right after one works even when server clocks differ.
    /// </summary>
    public async Task<long> GetIssueTimeAsync(string userId)
    {
        var revokedAt = (long?)await _redis.StringGetAsync(RevokedKey(userId)) ?? 0;
        return Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), revokedAt + 1);
    }

    public async Task RevokeAccessTokenAsync(string tokenId, DateTimeOffset expiresAt)
    {
        var remaining = expiresAt - DateTimeOffset.UtcNow + TokenValidationParameters.DefaultClockSkew;
        if (remaining > TimeSpan.Zero) await _redis.StringSetAsync(BlacklistKey(tokenId), "revoked", remaining);
    }

    /// <summary>A token without an issue time comes from an older version and counts as issued before anything.</summary>
    public async Task<bool> IsRevokedAsync(string userId, string? tokenId, long issuedAt)
    {
        if (tokenId is not null && await _redis.KeyExistsAsync(BlacklistKey(tokenId))) return true;

        var revokedAt = (long?)await _redis.StringGetAsync(RevokedKey(userId));
        return revokedAt >= issuedAt;
    }

    internal static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static RedisKey RefreshKey(string userId) => $"{ApplicationConst.RefreshTokenPrefix}:{userId}";
    private static RedisKey RevokedKey(string userId) => $"{ApplicationConst.RevokedPrefix}:{userId}";
    private static RedisKey BlacklistKey(string tokenId) => $"{ApplicationConst.BlacklistPrefix}:{tokenId}";
}
