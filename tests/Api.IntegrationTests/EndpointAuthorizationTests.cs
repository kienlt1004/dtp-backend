using System.Net;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

/// <summary>Reads the real endpoint list, so a new write endpoint without a decision about access fails here.</summary>
[Collection(ApiCollection.Name)]
public class EndpointAuthorizationTests(ApiFixture fixture)
{
    private static readonly string[] WriteMethods = ["POST", "PUT", "PATCH", "DELETE"];

    private static readonly HashSet<string> PublicEndpoints =
    [
        "POST api/authentication/login",
        "POST api/authentication/register",
        "POST api/authentication/refresh",
        "POST api/authentication/confirmation",
        "POST api/authentication/forget-password",
        "POST api/authentication/reset-password",
        "POST api/company",
        "POST api/company/resubmit",
        "POST api/payment/callback"
    ];

    private static readonly string[] NotAdmin = [ApplicationRole.TOURIST, ApplicationRole.MANAGER, ApplicationRole.OPERATOR];
    private static readonly string[] OnlyTourist = [ApplicationRole.TOURIST];
    private static readonly string[] BelowOperator = [ApplicationRole.TOURIST, ApplicationRole.MANAGER];

    /// <summary>Write endpoint and the roles that must get 403. An empty list means that every user has a use for it.</summary>
    private static readonly Dictionary<string, string[]> ForbiddenRoles = new()
    {
        ["PUT api/category/{id}"] = NotAdmin,
        ["POST api/category"] = NotAdmin,
        ["DELETE api/category/{id}"] = NotAdmin,
        ["DELETE api/company/{id:guid}"] = NotAdmin,
        ["PUT api/company/grant"] = NotAdmin,
        ["PUT api/system"] = NotAdmin,
        ["POST api/voucher"] = NotAdmin,
        ["PUT api/voucher/{id}"] = NotAdmin,
        ["DELETE api/voucher/{id}"] = NotAdmin,
        ["POST api/wallet/external-transaction/{id}/accept"] = NotAdmin,
        ["POST api/wallet/external-transaction/{id}/reject"] = NotAdmin,

        ["PUT api/company"] = BelowOperator,
        ["POST api/user"] = BelowOperator,

        ["POST api/destination"] = OnlyTourist,
        ["PUT api/destination/{id}"] = OnlyTourist,
        ["DELETE api/destination/{id}"] = OnlyTourist,
        ["POST api/tour"] = OnlyTourist,
        ["PUT api/tour/tourinfor/{id}"] = OnlyTourist,
        ["PUT api/tour/tourdestination/{id}"] = OnlyTourist,
        ["DELETE api/tour/tourschedule/{id}"] = OnlyTourist,
        ["POST api/tour/addschedule/{id}"] = OnlyTourist,
        ["PUT api/tour/scheduleticket/{id}"] = OnlyTourist,
        ["PUT api/tour/schedule/{id}/capacity"] = OnlyTourist,
        ["PUT api/tour/closetour/{id}"] = OnlyTourist,

        // Limited to the caller's own data by the handlers, see the tests of each area
        ["POST api/authentication/logout"] = [],
        ["PUT api/authentication/store-token"] = [],
        ["POST api/basket"] = [],
        ["PUT api/basket"] = [],
        ["DELETE api/basket"] = [],
        ["DELETE api/basket/{id}"] = [],
        ["POST api/media"] = [],
        ["POST api/order"] = [],
        ["PUT api/order/{id}"] = [],
        ["POST api/payment"] = [],
        ["PUT api/payment/{id}"] = [],
        ["POST api/tour/feedback"] = [],
        ["POST api/tour/rating"] = [],
        ["PUT api/user"] = [],
        ["DELETE api/user/{id}"] = [],
        ["PUT api/user/password"] = [],
        ["POST api/wallet/deposit"] = [],
        ["POST api/wallet/withdraw"] = [],
        ["POST api/wallet/tranfer"] = []
    };

    [Fact]
    public void Every_write_endpoint_requires_authorization_unless_it_is_listed_as_public()
    {
        var unprotected = GetWriteEndpoints()
            .Where(x => x.Endpoint.Metadata.GetMetadata<IAuthorizeData>() is null
                        || x.Endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(x => x.Name)
            .Order();

        Assert.Equal(PublicEndpoints.Order(), unprotected);
    }

    [Fact]
    public void Every_protected_api_endpoint_states_which_roles_are_refused()
    {
        var protectedEndpoints = GetWriteEndpoints().Select(x => x.Name)
            .Where(x => x.Contains(" api/") && !PublicEndpoints.Contains(x));

        Assert.Equal(protectedEndpoints.Order(), ForbiddenRoles.Keys.Order());
    }

    [Fact]
    public async Task Anonymous_callers_get_401_from_every_protected_write_endpoint()
    {
        using var client = fixture.CreateClient();

        await AssertRejectedAsync(client, ForbiddenRoles.Keys, HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(ApplicationRole.TOURIST)]
    [InlineData(ApplicationRole.MANAGER)]
    [InlineData(ApplicationRole.OPERATOR)]
    public async Task Wrong_role_gets_403(string role)
    {
        var companyId = role == ApplicationRole.TOURIST ? (Guid?)null : await fixture.CreateCompanyAsync();
        var (_, client) = await fixture.CreateLoggedInUserAsync(role, companyId);
        using var _ = client;

        await AssertRejectedAsync(client, ForbiddenRoles.Where(x => x.Value.Contains(role)).Select(x => x.Key),
            HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("/api/tour/admin/analys", ApplicationRole.OPERATOR, HttpStatusCode.Forbidden)]
    [InlineData("/api/tour/admin/analys", ApplicationRole.ADMIN, HttpStatusCode.OK)]
    [InlineData("/api/tour/admin/analys", null, HttpStatusCode.Unauthorized)]
    [InlineData("/api/tour/operator/analys", ApplicationRole.TOURIST, HttpStatusCode.Forbidden)]
    [InlineData("/api/tour/operator/analys", ApplicationRole.MANAGER, HttpStatusCode.OK)]
    [InlineData("/api/tour/operator/analys", null, HttpStatusCode.Unauthorized)]
    [InlineData("/api/tour/feedback", ApplicationRole.TOURIST, HttpStatusCode.Forbidden)]
    [InlineData("/api/tour/feedback", null, HttpStatusCode.Unauthorized)]
    [InlineData("/api/voucher/own", null, HttpStatusCode.Unauthorized)]
    [InlineData("/api/voucher/own", ApplicationRole.TOURIST, HttpStatusCode.OK)]
    [InlineData("/api/basket", null, HttpStatusCode.Unauthorized)]
    [InlineData("/api/basket", ApplicationRole.TOURIST, HttpStatusCode.OK)]
    [InlineData("/api/wallet/deposit", null, HttpStatusCode.Unauthorized)]
    [InlineData("/api/wallet/deposit", ApplicationRole.TOURIST, HttpStatusCode.OK)]
    [InlineData("/api/wallet/deposit/1", null, HttpStatusCode.Unauthorized)]
    [InlineData("/api/wallet/deposit/1", ApplicationRole.ADMIN, HttpStatusCode.NotFound)]
    [InlineData("/hangfire", null, HttpStatusCode.Unauthorized)]
    [InlineData("/hangfire", ApplicationRole.OPERATOR, HttpStatusCode.Forbidden)]
    [InlineData("/hangfire", ApplicationRole.ADMIN, HttpStatusCode.OK)]
    [InlineData("/swagger/v1/swagger.json", null, HttpStatusCode.NotFound)]
    [InlineData("/$odata", null, HttpStatusCode.NotFound)]
    public async Task Protected_reads(string url, string? role, HttpStatusCode expected)
    {
        var companyId = role == ApplicationRole.MANAGER ? await fixture.CreateCompanyAsync() : (Guid?)null;
        using var client = role is null
            ? fixture.CreateClient()
            : (await fixture.CreateLoggedInUserAsync(role, companyId)).Client;

        using var response = await client.GetAsync(url);

        Assert.Equal(expected, response.StatusCode);
    }

    private async Task AssertRejectedAsync(HttpClient client, IEnumerable<string> endpoints, HttpStatusCode expected)
    {
        var before = await fixture.GetDatabaseStateAsync();
        var wrong = new List<string>();

        foreach (var endpoint in endpoints)
        {
            var parts = endpoint.Split(' ');
            var url = "/" + parts[1].Replace("{id:guid}", "{id}").Replace("{id}", Guid.NewGuid().ToString());
            using var response = await client.SendJsonAsync(parts[0], url, new { });
            if (response.StatusCode != expected) wrong.Add($"{endpoint}: {(int)response.StatusCode}");
        }

        Assert.Empty(wrong);
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
    }

    private List<(string Name, RouteEndpoint Endpoint)> GetWriteEndpoints() =>
        fixture.Factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(x => x.Endpoints)
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Intersect(WriteMethods)
                .Select(method => ($"{method} {endpoint.RoutePattern.RawText!.ToLowerInvariant()}", endpoint)))
            .DistinctBy(x => x.Item1)
            .ToList();
}
