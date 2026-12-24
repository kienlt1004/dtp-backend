using System.Text;
using DotNetEnv;

namespace Api.Extensions;

public static class ConfigurationExtensions
{
    /// <summary>Environment name used by the integration tests: no .env file or user secrets are read.</summary>
    public const string TestingEnvironment = "Testing";

    private const int MinimumJwtKeyBytes = 32;
    private const string JwtKey = "Environment:JwtSettings:Key";
    private const int OutboxKeyBytes = 32;
    private const string OutboxKey = "Environment:Outbox:EncryptionKey";

    private static readonly string[] RequiredKeys =
    [
        "Environment:ConnectionStrings:DefaultConnection",
        JwtKey,
        "Environment:JwtSettings:Issuer",
        "Environment:JwtSettings:Audience",
        "Environment:Redis:Endpoint",
        "Environment:RabbitMQ:Host",
        OutboxKey,
        "Environment:PayOS:ClientId",
        "Environment:PayOS:ApiKey",
        "Environment:PayOS:ChecksumKey",
        "Environment:CloudinarySettings:CloudName",
        "Environment:CloudinarySettings:ApiKey",
        "Environment:CloudinarySettings:ApiSecret"
    ];

    /// <summary>
    /// Precedence, lowest to highest: appsettings, user secrets, .env, real environment variables, command line.
    /// </summary>
    public static void AddLocalConfiguration(this WebApplicationBuilder builder, string[] args)
    {
        if (builder.Environment.IsEnvironment(TestingEnvironment)) return;

        // NoClobber: a variable that is already set wins over the same variable in .env
        Env.NoClobber().TraversePath().Load();
        builder.Configuration.AddSecretsBelowEnvironment(args);
    }

    public static IConfigurationBuilder AddSecretsBelowEnvironment(this IConfigurationBuilder configuration,
        string[] args)
    {
        // Sources added later win, so the environment and command line are added again after user secrets
        return configuration
            .AddUserSecrets<Program>(optional: true)
            .AddEnvironmentVariables()
            .AddCommandLine(args);
    }

    /// <summary>Stops startup when required settings are missing. Reports key names only, never values.</summary>
    public static void ValidateRequiredConfiguration(this IConfiguration configuration)
    {
        var problems = RequiredKeys
            .Where(key => string.IsNullOrWhiteSpace(configuration[key]))
            .Select(key => $"{key} is missing")
            .ToList();

        var jwtKey = configuration[JwtKey];
        if (!string.IsNullOrWhiteSpace(jwtKey) && Encoding.UTF8.GetByteCount(jwtKey) < MinimumJwtKeyBytes)
        {
            problems.Add($"{JwtKey} must be at least {MinimumJwtKeyBytes} bytes");
        }

        var outboxKey = configuration[OutboxKey];
        if (!string.IsNullOrWhiteSpace(outboxKey) && !IsBase64(outboxKey, OutboxKeyBytes))
        {
            problems.Add($"{OutboxKey} must be {OutboxKeyBytes} bytes in Base64, for example from 'openssl rand -base64 {OutboxKeyBytes}'");
        }

        if (problems.Count == 0) return;

        throw new InvalidOperationException(
            $"Invalid configuration: {string.Join("; ", problems)}. " +
            "Set these with environment variables (use '__' instead of ':'), a .env file or user secrets. " +
            "See .env.example.");
    }

    private static bool IsBase64(string value, int byteCount)
    {
        var bytes = new byte[value.Length];
        return Convert.TryFromBase64String(value, bytes, out var written) && written == byteCount;
    }
}
