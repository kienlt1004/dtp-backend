using System.Security.Cryptography;

namespace Api.IntegrationTests.Infrastructure;

/// <summary>Settings generated for one test run. Nothing is read from appsettings secrets, .env or user secrets.</summary>
public static class TestConfiguration
{
    public static Dictionary<string, string> Create() => new()
    {
        ["Logging:LogLevel:Default"] = "Warning",
        ["Environment:ConnectionStrings:DefaultConnection"] = "Server=localhost;Port=1;Database=unused;",
        ["Environment:Redis:Endpoint"] = "localhost:1",
        ["Environment:Redis:Password"] = "",
        ["Environment:Redis:User"] = "",
        ["Environment:JwtSettings:Key"] = RandomValue(),
        ["Environment:JwtSettings:Issuer"] = "https://issuer.test",
        ["Environment:JwtSettings:Audience"] = "https://audience.test",
        ["Environment:JwtSettings:AccessTokenExpirationMinutes"] = "120",
        ["Environment:JwtSettings:RefreshTokenExpirationDays"] = "7",
        ["Environment:PayOS:ClientId"] = RandomValue(),
        ["Environment:PayOS:ApiKey"] = RandomValue(),
        ["Environment:PayOS:ChecksumKey"] = RandomValue(),
        ["Environment:CloudinarySettings:CloudName"] = "test",
        ["Environment:CloudinarySettings:ApiKey"] = RandomValue(),
        ["Environment:CloudinarySettings:ApiSecret"] = RandomValue(),
        ["Environment:RabbitMQ:Host"] = "localhost",
        ["Environment:RabbitMQ:Port"] = "1",
        ["Environment:RabbitMQ:VirtualHost"] = "/",
        ["Environment:RabbitMQ:Username"] = "",
        ["Environment:RabbitMQ:Password"] = "",
        ["Environment:RabbitMQ:UseSsl"] = "false",
        ["Environment:Outbox:EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        ["Environment:Outbox:RetrySeconds"] = "1",
        ["Environment:ConfirmUrl:AllowedOrigins"] = "https://client.test,dtpapp://confirm",
        // High, so that only the host made for that test is ever limited
        ["Environment:RateLimiting:Login:PermitLimit"] = "100000",
        ["Environment:RateLimiting:Register:PermitLimit"] = "100000",
        ["Environment:RateLimiting:Password:PermitLimit"] = "100000",
        ["Environment:RateLimiting:Refresh:PermitLimit"] = "100000",
        ["Environment:RateLimiting:CompanyRegistration:PermitLimit"] = "100000",
        ["Environment:RateLimiting:CompanyResubmission:PermitLimit"] = "100000",
        ["Environment:RateLimiting:TourSearch:PermitLimit"] = "100000",
        ["Environment:SeedAdmin:Password"] = "",
        ["Environment:SeedOperator:Password"] = ""
    };

    /// <summary>A random password that satisfies the Identity password policy.</summary>
    public static string RandomPassword() => $"Aa1@{RandomValue()}";

    private static string RandomValue() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}
