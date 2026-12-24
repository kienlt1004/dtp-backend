using Application.Common;

namespace Api.Extensions;

public static class ConfirmUrlExtensions
{
    private const string AllowedOriginsKey = "Environment:ConfirmUrl:AllowedOrigins";

    /// <summary>
    /// Uses the CORS origins when no own list is configured: the websites that call the API are normally the ones that
    /// handle its links. With neither list, Development accepts any website and other environments accept nothing.
    /// </summary>
    public static ConfirmUrlPolicy CreateConfirmUrlPolicy(this IConfiguration configuration, IHostEnvironment environment)
    {
        var origins = new List<Uri>();
        foreach (var value in configuration.GetList(AllowedOriginsKey))
        {
            origins.Add(Uri.TryCreate(value, UriKind.Absolute, out var uri)
                ? uri
                : throw new InvalidOperationException(
                    $"Invalid configuration: {AllowedOriginsKey} must hold absolute addresses such as https://app.example.com."));
        }

        if (origins.Count == 0)
        {
            foreach (var value in configuration.GetList(CorsExtensions.AllowedOriginsKey))
            {
                if (Uri.TryCreate(value, UriKind.Absolute, out var uri)) origins.Add(uri);
            }
        }

        return new ConfirmUrlPolicy(origins, allowAnyWebsite: origins.Count == 0 && environment.IsDevelopment());
    }

    public static void WarnWhenConfirmUrlsAreRejected(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<ConfirmUrlPolicy>().RejectsEverything) return;

        app.Logger.LogWarning(
            "{Key} and {FallbackKey} are empty: registration, password reset, email change, user creation and company approval are rejected",
            AllowedOriginsKey, CorsExtensions.AllowedOriginsKey);
    }
}
