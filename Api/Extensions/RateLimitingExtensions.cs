using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Application.Common;
using Microsoft.AspNetCore.RateLimiting;

namespace Api.Extensions;

/// <summary>Names of the policies, and of their sections under Environment:RateLimiting.</summary>
public static class RateLimitPolicies
{
    public const string Login = "Login";
    public const string Register = "Register";
    public const string Password = "Password";
    public const string Refresh = "Refresh";
    public const string CompanyRegistration = "CompanyRegistration";
    public const string CompanyResubmission = "CompanyResubmission";
    public const string TourSearch = "TourSearch";
}

public static class RateLimitingExtensions
{
    private const string SectionKey = "Environment:RateLimiting";

    private record Limit(int PermitLimit, int WindowSeconds);

    // Many users can share one address (office, mobile network), so these stop scripts rather than people
    private static readonly Dictionary<string, Limit> Defaults = new()
    {
        [RateLimitPolicies.Login] = new(20, 60),
        [RateLimitPolicies.Register] = new(10, 600),
        [RateLimitPolicies.Password] = new(10, 600),
        [RateLimitPolicies.Refresh] = new(60, 60),
        [RateLimitPolicies.CompanyRegistration] = new(5, 3600),
        [RateLimitPolicies.CompanyResubmission] = new(10, 3600),
        [RateLimitPolicies.TourSearch] = new(300, 60)
    };

    /// <summary>Fixed window per client address. The counters are in memory, so each API instance has its own.</summary>
    public static IServiceCollection AddConfiguredRateLimiting(this IServiceCollection services,
        IConfiguration configuration)
    {
        return services.AddRateLimiter(options =>
        {
            foreach (var (name, defaults) in Defaults)
            {
                var section = configuration.GetSection($"{SectionKey}:{name}");
                var permitLimit = ReadPositive(section, nameof(Limit.PermitLimit), defaults.PermitLimit);
                var window = TimeSpan.FromSeconds(
                    ReadPositive(section, nameof(Limit.WindowSeconds), defaults.WindowSeconds));

                options.AddPolicy(name, context => RateLimitPartition.GetFixedWindowLimiter(
                    GetPartitionKey(context.Connection.RemoteIpAddress),
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = window }));
            }

            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                var response = context.HttpContext.Response;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    response.Headers.RetryAfter =
                        ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                await response.WriteAsJsonAsync(
                    ApiResponse<object>.Failure("Too many requests. Please try again later.", response.StatusCode),
                    cancellationToken);
            };
        });
    }

    private static int ReadPositive(IConfiguration section, string key, int fallback) =>
        int.TryParse(section[key], out var value) && value > 0 ? value : fallback;

    /// <summary>One IPv6 customer usually owns a whole /64, so those addresses count as one client.</summary>
    private static string GetPartitionKey(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();

        return Convert.ToHexString(address.GetAddressBytes(), 0, 8);
    }
}
