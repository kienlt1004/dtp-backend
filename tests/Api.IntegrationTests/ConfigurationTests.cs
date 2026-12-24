using Api.Extensions;
using Api.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.CommandLine;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;

namespace Api.IntegrationTests;

/// <summary>These hosts stop before opening any connection, so no container is needed.</summary>
public class ConfigurationTests
{
    [Theory]
    [InlineData("Environment:ConnectionStrings:DefaultConnection")]
    [InlineData("Environment:JwtSettings:Key")]
    [InlineData("Environment:JwtSettings:Issuer")]
    [InlineData("Environment:JwtSettings:Audience")]
    [InlineData("Environment:Redis:Endpoint")]
    [InlineData("Environment:RabbitMQ:Host")]
    [InlineData("Environment:Outbox:EncryptionKey")]
    [InlineData("Environment:PayOS:ClientId")]
    [InlineData("Environment:PayOS:ApiKey")]
    [InlineData("Environment:PayOS:ChecksumKey")]
    [InlineData("Environment:CloudinarySettings:CloudName")]
    [InlineData("Environment:CloudinarySettings:ApiKey")]
    [InlineData("Environment:CloudinarySettings:ApiSecret")]
    public void Missing_setting_stops_startup_and_names_only_the_key(string key)
    {
        var settings = TestConfiguration.Create();
        settings[key] = "";

        var message = StartAndGetError(settings);

        Assert.Contains($"{key} is missing", message);
        AssertNoValues(settings, message);
    }

    [Fact]
    public void Short_jwt_key_stops_startup_without_showing_it()
    {
        var settings = TestConfiguration.Create();
        settings["Environment:JwtSettings:Key"] = "31-bytes-is-too-short-for-hs256";

        var message = StartAndGetError(settings);

        Assert.Contains("Environment:JwtSettings:Key must be at least 32 bytes", message);
        AssertNoValues(settings, message);
    }

    [Theory]
    [InlineData("this-is-not-valid-base64!")]
    [InlineData("dG9vLXNob3J0LWtleS1mb3ItYWVz")]
    public void Unusable_outbox_key_stops_startup_without_showing_it(string key)
    {
        var settings = TestConfiguration.Create();
        settings["Environment:Outbox:EncryptionKey"] = key;

        var message = StartAndGetError(settings);

        Assert.Contains("Environment:Outbox:EncryptionKey must be 32 bytes in Base64", message);
        AssertNoValues(settings, message);
    }

    [Fact]
    public void Environment_variables_and_command_line_win_over_user_secrets()
    {
        // The sources are inspected without being built, so the developer's real secrets are never read
        var sources = new ConfigurationBuilder().AddSecretsBelowEnvironment(["--key=value"]).Sources.ToList();

        var secrets = sources.FindIndex(x => x is JsonConfigurationSource { Path: "secrets.json" });
        var environment = sources.FindIndex(x => x is EnvironmentVariablesConfigurationSource);
        var commandLine = sources.FindIndex(x => x is CommandLineConfigurationSource);

        Assert.True(secrets >= 0);
        Assert.True(environment > secrets);
        Assert.True(commandLine > environment);
    }

    private static string StartAndGetError(Dictionary<string, string> settings)
    {
        using var factory = new DtpWebApplicationFactory(settings);
        return Assert.Throws<InvalidOperationException>(() => factory.Server).Message;
    }

    private static void AssertNoValues(Dictionary<string, string> settings, string message)
    {
        // Short values such as "/" or "test" can appear in the text by chance
        Assert.All(settings.Values.Where(x => x.Length > 12), value => Assert.DoesNotContain(value, message));
    }
}
