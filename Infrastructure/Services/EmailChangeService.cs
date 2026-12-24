using System.Security.Cryptography;
using System.Text.Json;
using Application.Contracts.Authentication;
using Domain.Constants;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

namespace Infrastructure.Services;

/// <summary>
/// The change is stored under the hash of its token. A second key per user holds the current hash, so a newer change
/// or <see cref="SessionService.RevokeAllAsync"/> makes older links useless.
/// </summary>
public class EmailChangeService(IConnectionMultiplexer redis) : IEmailChangeService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    // Lua instead of GETDEL, which needs Redis 6.2
    private const string TakeScript =
        """
        local value = redis.call('GET', KEYS[1])
        redis.call('DEL', KEYS[1])
        return value
        """;

    private readonly IDatabase _redis = redis.GetDatabase();

    public async Task<string> CreateAsync(string userId, string newEmail)
    {
        var token = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var hash = SessionService.Hash(token);

        await _redis.StringSetAsync(ChangeKey(hash),
            JsonSerializer.Serialize(new PendingEmailChange(userId, newEmail)), Lifetime);
        await _redis.StringSetAsync(UserKey(userId), hash, Lifetime);
        return token;
    }

    public async Task<PendingEmailChange?> TakeAsync(string token)
    {
        var hash = SessionService.Hash(token);
        var value = (string?)await _redis.ScriptEvaluateAsync(TakeScript, [ChangeKey(hash)]);
        if (value is null) return null;

        var change = JsonSerializer.Deserialize<PendingEmailChange>(value)!;
        if (await _redis.StringGetAsync(UserKey(change.UserId)) != hash) return null;

        await _redis.KeyDeleteAsync(UserKey(change.UserId));
        return change;
    }

    internal static RedisKey UserKey(string userId) => $"{ApplicationConst.EmailChangePrefix}:user:{userId}";
    private static RedisKey ChangeKey(string hash) => $"{ApplicationConst.EmailChangePrefix}:{hash}";
}
