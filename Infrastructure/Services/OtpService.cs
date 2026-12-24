using Application.Contracts.Authentication;
using Application.Contracts.Persistence;
using Domain.Constants;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using StackExchange.Redis;

namespace Infrastructure.Services;

public class OtpService(IConnectionMultiplexer redis, IDtpDbContext context) : IOtpService
{
    private const int MaxAttempts = 5;
    private const int AttemptWindowSeconds = 300;

    // Longer than a code can stay valid (one time step before and after the current one)
    private static readonly TimeSpan UsedCodeLifetime = TimeSpan.FromMinutes(3);

    private const string CountScript =
        """
        local count = redis.call('INCR', KEYS[1])
        if count == 1 then
            redis.call('EXPIRE', KEYS[1], ARGV[1])
        end
        return count
        """;

    private readonly IDatabase _redis = redis.GetDatabase();

    public async Task<OtpStatus> VerifyAsync(User user, string code)
    {
        // Counted before the check, so that parallel guesses cannot pass the limit
        RedisKey attemptKey = $"{ApplicationConst.OtpAttemptPrefix}:{user.Id}";
        var attempts = (long)await _redis.ScriptEvaluateAsync(CountScript, [attemptKey], [AttemptWindowSeconds]);
        if (attempts > MaxAttempts) return OtpStatus.TooManyAttempts;

        var totp = new Totp(Base32Encoding.ToBytes(user.OtpKey));
        if (!totp.VerifyTotp(code, out var timeStep, VerificationWindow.RfcSpecifiedNetworkDelay))
        {
            return OtpStatus.Invalid;
        }

        // The key is part of the name: after a new enrolment, a code of the new key in the same time step is another code
        var keyHash = SessionService.Hash(user.OtpKey!)[..16];
        var isFirstUse = await _redis.StringSetAsync($"{ApplicationConst.OtpUsedPrefix}:{user.Id}:{keyHash}:{timeStep}",
            "used", UsedCodeLifetime, When.NotExists);
        if (!isFirstUse) return OtpStatus.Invalid;

        await _redis.KeyDeleteAsync(attemptKey);
        return OtpStatus.Valid;
    }

    public async Task<bool> IsKeyExposedAsync(string userId) =>
        Guid.TryParse(userId, out var refId) && await context.ImageUrls.AnyAsync(x => x.RefId == refId);
}
