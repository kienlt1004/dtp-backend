using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using IPNetwork = Microsoft.AspNetCore.HttpOverrides.IPNetwork;

namespace Api.Extensions;

public static class ForwardedHeadersExtensions
{
    private const string TrustedProxiesKey = "Environment:TrustedProxies";

    /// <summary>
    /// Reads the client address from X-Forwarded-For, but only when the request comes from a configured proxy.
    /// Anyone else could send that header to escape the rate limits.
    /// </summary>
    public static void UseTrustedForwardedHeaders(this WebApplication app)
    {
        var proxies = app.Configuration.GetList(TrustedProxiesKey);
        if (proxies.Length == 0) return;

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            // Every hop has to be a trusted proxy, so the number of hops needs no limit of its own
            ForwardLimit = null
        };
        options.KnownProxies.Clear();
        options.KnownNetworks.Clear();

        foreach (var proxy in proxies)
        {
            if (IPAddress.TryParse(proxy, out var address)) options.KnownProxies.Add(address);
            else if (IPNetwork.TryParse(proxy, out var network)) options.KnownNetworks.Add(network);
            else throw new InvalidOperationException(
                $"Invalid configuration: {TrustedProxiesKey} must hold IP addresses or CIDR ranges.");
        }

        app.UseForwardedHeaders(options);
    }
}
