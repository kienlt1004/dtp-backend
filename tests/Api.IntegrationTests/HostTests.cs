using System.Net;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class HostTests(ApiFixture fixture)
{
    [Fact]
    public async Task Public_tour_list_responds()
    {
        using var client = fixture.CreateClient();

        using var response = await client.GetAsync("/api/tour");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Created_user_can_call_an_endpoint_that_needs_login()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId);
        using var _ = client;
        using var anonymous = fixture.CreateClient();

        using var anonymousResponse = await anonymous.PostAsync("/api/authentication/logout", null);
        using var response = await client.PostAsync("/api/authentication/logout", null);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(companyId, user.CompanyId);
    }

    [Fact]
    public void Test_host_does_not_read_user_secrets()
    {
        var configuration = (IConfigurationRoot)fixture.Factory.Services.GetRequiredService<IConfiguration>();

        Assert.DoesNotContain(configuration.Providers.OfType<JsonConfigurationProvider>(),
            x => x.Source.Path == "secrets.json");
    }
}
