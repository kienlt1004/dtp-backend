using Application.Contracts.Caching;
using Domain.Constants;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using StackExchange.Redis;

namespace Infrastructure.Services;

public class RedisCacheService(IDistributedCache redisCache, IConnectionMultiplexer connection,
    ILogger<RedisCacheService> logger) : IRedisCacheService, IOutputCacheStore
{
    private const long MaxStoredBytesPerMinute = 64 * 1024 * 1024;
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan EvictionTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PauseAfterFailure = TimeSpan.FromSeconds(5);

    private long _pausedUntil;

    public async Task<T?> GetDataAsync<T>(string key) where T : class
    {
        var data = await redisCache.GetStringAsync(key);
        if (string.IsNullOrEmpty(data)) return null;
        if (typeof(T) == typeof(string))
        {
            return data as T;
        }

        return JsonConvert.DeserializeObject<T>(data);
    }

    public async Task SetDataAsync<T>(string key, T data, TimeSpan? expiration = null) where T : class
    {
        var options = new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = expiration ?? TimeSpan.FromMinutes(1)
        };
        
        var storedValue = data as string ?? JsonConvert.SerializeObject(data);
        await redisCache.SetStringAsync(key, storedValue, options);
    }

    public async Task<bool> RemoveDataAsync(string key)
    {
        await redisCache.RemoveAsync(key).WaitAsync(EvictionTimeout);
        return true;
    }

    /// <summary>
    /// Changes with every eviction. It is part of the key of a cached answer and is read before the answer is made, so an
    /// answer from before a change that is stored after it is never found. Null when Redis does not answer.
    /// </summary>
    public async Task<string?> GetTagVersionAsync(string tag)
    {
        var version = await TryAsync(redis => redis.StringGetAsync(TagKey(tag)));
        return version is null ? null : version.Value.IsNull ? "none" : version.Value.ToString();
    }

    /// <summary>The old answers are not deleted. Nothing finds them any more, and they expire soon.</summary>
    public async ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken) =>
        await connection.GetDatabase().StringSetAsync(TagKey(tag), Guid.NewGuid().ToString("N"))
            .WaitAsync(EvictionTimeout, cancellationToken);

    public async ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) =>
        await TryAsync(redis => redis.StringGetAsync(AnswerKey(key))) is { IsNull: false } answer ? (byte[]?)answer : null;

    public async ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken)
    {
        // Every query string is an entry of its own, so without a limit anybody could fill Redis
        RedisKey counter = $"{ApplicationConst.OutputCachePrefix}:bytes:{DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60}";
        var stored = await TryAsync(redis => redis.StringIncrementAsync(counter, value.Length));
        if (stored is null or > MaxStoredBytesPerMinute) return;

        await TryAsync(redis => redis.StringSetAsync(AnswerKey(key), value, validFor));
        await TryAsync(redis => redis.KeyExpireAsync(counter, TimeSpan.FromMinutes(2)));
    }

    /// <summary>A cached answer is only a shortcut: when Redis is slow or down, the request goes on without it.</summary>
    private async Task<T?> TryAsync<T>(Func<IDatabase, Task<T>> action) where T : struct
    {
        if (Environment.TickCount64 < Volatile.Read(ref _pausedUntil)) return null;

        try
        {
            return await action(connection.GetDatabase()).WaitAsync(AnswerTimeout);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            Volatile.Write(ref _pausedUntil, Environment.TickCount64 + (long)PauseAfterFailure.TotalMilliseconds);
            logger.LogWarning(ex, "Answers are not cached for {Seconds} seconds, because Redis does not answer",
                PauseAfterFailure.TotalSeconds);
            return null;
        }
    }

    private static RedisKey AnswerKey(string key) => $"{ApplicationConst.OutputCachePrefix}:answer:{key}";
    private static RedisKey TagKey(string tag) => $"{ApplicationConst.OutputCachePrefix}:tag:{tag}";
}
