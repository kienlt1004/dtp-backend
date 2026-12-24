using Microsoft.Net.Http.Headers;

namespace Api.Extensions;

public static class CorsExtensions
{
    public const string PolicyName = "ConfiguredOrigins";
    public const string AllowedOriginsKey = "Environment:Cors:AllowedOrigins";

    /// <summary>Development accepts any origin. Elsewhere only the configured ones, and none when nothing is configured.</summary>
    public static IServiceCollection AddConfiguredCors(this IServiceCollection services, IConfiguration configuration,
        IHostEnvironment environment)
    {
        var origins = configuration.GetList(AllowedOriginsKey).Select(x => x.TrimEnd('/')).ToArray();

        return services.AddCors(options => options.AddPolicy(PolicyName, policy =>
        {
            // Without the last one, scripts of other origins cannot read the name of a downloaded file
            policy.AllowAnyHeader().AllowAnyMethod().WithExposedHeaders(HeaderNames.ContentDisposition);
            if (environment.IsDevelopment()) policy.AllowAnyOrigin();
            else policy.WithOrigins(origins);
        }));
    }

    public static void WarnWhenCorsIsClosed(this WebApplication app)
    {
        if (app.Environment.IsDevelopment() || app.Configuration.GetList(AllowedOriginsKey).Length > 0) return;

        app.Logger.LogWarning("{Key} is empty: browsers on other origins cannot call this API", AllowedOriginsKey);
    }
}
