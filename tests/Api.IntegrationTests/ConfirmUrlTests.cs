using System.Net;
using Api.Extensions;
using Api.IntegrationTests.Infrastructure;
using Application.Common;
using Domain.Constants;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class ConfirmUrlTests(ApiFixture fixture)
{
    [Theory]
    [InlineData("https://good.test", true)]
    [InlineData("https://good.test/confirm?lang=vi#top", true)]
    [InlineData("https://GOOD.test:443/confirm", true)]
    [InlineData("https://good.test:8443/confirm", false)]
    [InlineData("http://good.test/confirm", false)]
    [InlineData("http://localhost:3000/confirm", true)]
    [InlineData("http://localhost:3001/confirm", false)]
    [InlineData("https://good.test.evil.test", false)]
    [InlineData("https://good.test%2eevil.test", false)]
    [InlineData("https://sub.good.test", false)]
    [InlineData("https://good.test@evil.test", false)]
    [InlineData("https://user:password@good.test", false)]
    [InlineData("https://evil.test\\@good.test", false)]
    [InlineData("https://evil.test\\.good.test", false)]
    [InlineData("https:\\\\good.test", false)]
    [InlineData("https://good.test\\@evil.test", false)]
    [InlineData("https://evil.test/https://good.test", false)]
    [InlineData("https://evil.test?https://good.test", false)]
    [InlineData("https://evil.test#@good.test", false)]
    [InlineData(" https://good.test", false)]
    [InlineData("https://good.test/\n", false)]
    [InlineData("https://good.test/\"><a href=x>", false)]
    [InlineData("//good.test/confirm", false)]
    [InlineData("/confirm", false)]
    [InlineData("good.test/confirm", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("dtpapp://confirm", true)]
    [InlineData("dtpapp://confirm/email", true)]
    [InlineData("dtpapp://other", false)]
    [InlineData("otherapp://confirm", false)]
    [InlineData("", false)]
    public void Only_configured_origins_are_allowed(string url, bool allowed)
    {
        var policy = CreatePolicy("https://good.test/, http://localhost:3000, dtpapp://confirm", "https://cors.test", "Production");

        Assert.Equal(allowed, policy.IsAllowed(url));
    }

    [Fact]
    public void Cors_origins_are_used_only_without_an_own_list()
    {
        Assert.True(CreatePolicy("", "https://cors.test", "Production").IsAllowed("https://cors.test/confirm"));
        Assert.False(CreatePolicy("https://good.test", "https://cors.test", "Production").IsAllowed("https://cors.test"));
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    public void Without_configuration_only_development_accepts_websites(string environment, bool allowed)
    {
        var policy = CreatePolicy("", "", environment);

        Assert.Equal(allowed, policy.IsAllowed("https://any.test"));
        Assert.Equal(allowed, policy.IsAllowed("http://localhost:3000"));
        Assert.Equal(!allowed, policy.RejectsEverything);
        Assert.False(policy.IsAllowed("javascript:alert(1)"));
        Assert.False(policy.IsAllowed("dtpapp://confirm"));
        Assert.False(policy.IsAllowed("https://good.test@evil.test"));
    }

    [Fact]
    public void Configured_development_is_as_strict_as_production() =>
        Assert.False(CreatePolicy("https://good.test", "", "Development").IsAllowed("https://any.test"));

    [Fact]
    public void Invalid_entry_stops_the_startup() =>
        Assert.Throws<InvalidOperationException>(() => CreatePolicy("good.test", "", "Production"));

    [Theory]
    [InlineData("https://evil.test/confirm")]
    [InlineData("https://client.test.evil.test/confirm")]
    [InlineData("https://client.test@evil.test/confirm")]
    [InlineData("https://client.test\\@evil.test/confirm")]
    public async Task Every_endpoint_rejects_a_foreign_url_and_sends_nothing(string confirmUrl)
    {
        var companyId = await fixture.CreateCompanyAsync();
        var (user, self) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = self;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        using var anonymous = fixture.CreateClient();
        var newName = $"user{Guid.NewGuid():N}";
        var newUser = new
        {
            name = "New User", userName = newName, email = $"{newName}@example.test", address = "1 Test Street",
            phoneNumber = "0912345678", password = TestConfiguration.RandomPassword(),
            roleName = ApplicationRole.MANAGER, companyId, confirmUrl
        };
        var before = await fixture.GetDatabaseStateAsync();
        var messages = fixture.Factory.PublishedMessages.Count;

        await AssertRejectedAsync(anonymous, "POST", "/api/authentication/register", newUser);
        await AssertRejectedAsync(admin, "POST", "/api/user", newUser);
        await AssertRejectedAsync(admin, "PUT", "/api/company/grant", new { companyId, confirmUrl });
        await AssertRejectedAsync(admin, "PUT", "/api/company/grant", new { companyId, confirmUrl, accept = false, reason = "Reason" });
        await AssertRejectedAsync(self, "PUT", "/api/user", new
        {
            id = user.Id, userName = user.UserName, name = "Changed", email = newUser.email, phoneNumber = "0912345678",
            address = "1 Test Street", roleName = "", confirmUrl
        });
        var known = await AssertRejectedAsync(anonymous, "POST", "/api/authentication/forget-password",
            new { email = user.Email, confirmUrl });
        var unknown = await AssertRejectedAsync(anonymous, "POST", "/api/authentication/forget-password",
            new { newUser.email, confirmUrl });

        Assert.Equal(known, unknown);
        Assert.Equal(messages, fixture.Factory.PublishedMessages.Count);
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
    }

    [Fact]
    public async Task App_link_is_sent_when_it_is_configured()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        using var client = fixture.CreateClient();

        using var response = await client.SendJsonAsync("POST", "/api/authentication/forget-password",
            new { email = user.Email, confirmUrl = "dtpapp://confirm" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var message = fixture.Factory.PublishedMessages.OfType<Application.Messaging.PasswordForget>().Single(x => x.Email == user.Email);
        Assert.StartsWith("dtpapp://confirm?confirmationToken=", message.ConfirmUrl);
    }

    [Fact]
    public async Task Unconfigured_host_warns_and_rejects()
    {
        var settings = new Dictionary<string, string>(fixture.Settings)
        {
            ["Environment:ConfirmUrl:AllowedOrigins"] = "",
            ["Environment:Cors:AllowedOrigins"] = ""
        };
        var log = new RecordingLoggerProvider();
        await using var factory = new DtpWebApplicationFactory(settings, services => services.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        await AssertRejectedAsync(client, "POST", "/api/authentication/forget-password",
            new { email = "nobody@example.test", confirmUrl = "https://client.test/confirm" });

        Assert.Contains(log.Messages, x => x.StartsWith("Environment:ConfirmUrl:AllowedOrigins and"));
        Assert.Contains(log.Messages, x => x.StartsWith("Environment:Cors:AllowedOrigins is empty"));
    }

    private static async Task<string> AssertRejectedAsync(HttpClient client, string method, string url, object body)
    {
        using var response = await client.SendJsonAsync(method, url, body);
        var content = await response.Content.ReadAsStringAsync();
        Assert.Equal((url, HttpStatusCode.BadRequest), (url, response.StatusCode));
        Assert.Contains(ConfirmUrlPolicy.RejectedMessage, content);
        return content;
    }

    private static ConfirmUrlPolicy CreatePolicy(string confirmOrigins, string corsOrigins, string environment) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Environment:ConfirmUrl:AllowedOrigins"] = confirmOrigins,
                ["Environment:Cors:AllowedOrigins"] = corsOrigins
            })
            .Build()
            .CreateConfirmUrlPolicy(new HostingEnvironment { EnvironmentName = environment });
}
