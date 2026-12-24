using Application.Contracts.Caching;
using Infrastructure.Services;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Api.OutputCachingPolicy;

/// <summary>
/// Caches answers for visitors who are not logged in, until a tour or something shown with it changes, see
/// <see cref="Infrastructure.Contexts.CacheEvictionInterceptor"/>. Use it only for endpoints whose answer depends on
/// nothing but the URL and that data: not on the user, the time or the number of free seats.
/// </summary>
public class PublicTourCachePolicy : IOutputCachePolicy
{
    public const string Name = "PublicTours";

    /// <summary>How old an answer can get when Redis was down while the data changed.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    public const int MaxAnswerBytes = 1024 * 1024;
    private const int MaxQueryLength = 1024;

    // What the formatters of OData look at
    private static readonly string[] Headers =
        [HeaderNames.Accept, HeaderNames.AcceptCharset, "OData-Version", "OData-MaxVersion", "Prefer"];

    async ValueTask IOutputCachePolicy.CacheRequestAsync(OutputCacheContext context, CancellationToken cancellationToken)
    {
        var version = IsPublic(context.HttpContext)
            ? await context.HttpContext.RequestServices.GetRequiredService<RedisCacheService>()
                .GetTagVersionAsync(CacheNames.PublicTours)
            : null;

        context.EnableOutputCaching = version is not null;
        context.AllowCacheLookup = version is not null;
        context.AllowCacheStorage = version is not null;
        context.AllowLocking = true;
        if (version is null) return;

        context.CacheVaryByRules.VaryByValues["version"] = version;
        context.CacheVaryByRules.QueryKeys = "*";
        context.CacheVaryByRules.HeaderNames = Headers;
        context.ResponseExpirationTimeSpan = Lifetime;
    }

    ValueTask IOutputCachePolicy.ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    ValueTask IOutputCachePolicy.ServeResponseAsync(OutputCacheContext context, CancellationToken cancellationToken)
    {
        var response = context.HttpContext.Response;
        if (response.StatusCode != StatusCodes.Status200OK || !StringValues.IsNullOrEmpty(response.Headers.SetCookie))
        {
            context.AllowCacheStorage = false;
        }

        return ValueTask.CompletedTask;
    }

    private static bool IsPublic(HttpContext context) =>
        HttpMethods.IsGet(context.Request.Method)
        && StringValues.IsNullOrEmpty(context.Request.Headers.Authorization)
        && context.User.Identity?.IsAuthenticated != true
        && context.Request.QueryString.Value?.Length is null or <= MaxQueryLength;
}
