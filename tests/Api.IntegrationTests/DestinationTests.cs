using System.Net;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

/// <summary>Destinations are shared by all companies.</summary>
[Collection(ApiCollection.Name)]
public class DestinationTests(ApiFixture fixture)
{
    [Theory]
    [InlineData(ApplicationRole.OPERATOR)]
    [InlineData(ApplicationRole.MANAGER)]
    public async Task Companies_can_read_and_add_destinations_but_not_change_them(string role)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(role, await fixture.CreateCompanyAsync())).Client;
        var id = await CreateAsync(client);
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, "PUT", $"/api/destination/{id}", Data("Changed")));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, "DELETE", $"/api/destination/{id}"));

        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
        Assert.Equal(HttpStatusCode.OK, await SendAsync(client, "GET", $"/api/destination/{id}"));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(client, "GET", $"/api/destination?$filter=id eq {id}&$select=name"));
    }

    [Fact]
    public async Task Admin_can_change_and_delete_a_destination()
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var id = await CreateAsync(admin);

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(admin, "PUT", $"/api/destination/{id}", Data("Changed")));
        Assert.Equal(("Changed", false), await GetAsync());
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(admin, "DELETE", $"/api/destination/{id}"));
        Assert.Equal(("Changed", true), await GetAsync());

        async Task<(string, bool)> GetAsync()
        {
            var destination = await FindAsync(id);
            return (destination.Name, destination.IsDeleted);
        }
    }

    [Fact]
    public async Task New_destination_takes_only_its_own_data_from_the_request()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, await fixture.CreateCompanyAsync());
        using var _ = client;
        var existingId = await CreateAsync(client);
        var name = $"Place {Guid.NewGuid():N}";

        foreach (var postedId in new[] { existingId, Guid.NewGuid() })
        {
            using var response = await client.SendJsonAsync("POST", "/api/destination", new
            {
                id = postedId, name, latitude = "1", longitude = "2", isDeleted = true, createdAt = "2001-01-01T00:00:00",
                createdBy = "someone", lastModified = "2001-01-01T00:00:00", lastModifiedBy = "someone",
                tourDestinations = new[] { new { tourId = Guid.NewGuid() } }
            });

            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var body = await response.ReadJsonAsync();
            Assert.Equal(["createdAt", "createdBy", "id", "lastModified", "lastModifiedBy", "latitude", "longitude", "name"],
                body.EnumerateObject().Select(x => x.Name).Order(StringComparer.Ordinal));
            var id = body.GetProperty("id").GetGuid();
            Assert.NotEqual(postedId, id);
            var created = await FindAsync(id);
            Assert.Equal((name, "1", "2", false, user.Id, user.Id), (created.Name, created.Latitude, created.Longitude,
                created.IsDeleted, created.CreatedBy, created.LastModifiedBy));
            Assert.True(created.CreatedAt.Year > 2001 && created.LastModified!.Value.Year > 2001);
        }

        Assert.Equal("Place", (await FindAsync(existingId)).Name);
    }

    [Theory]
    [InlineData("$expand=tourDestinations")]
    [InlineData("$expand=tourDestinations($expand=tour)")]
    [InlineData("$filter=tourDestinations/any(x: x/tour/company/taxCode ne null)")]
    public async Task Tours_and_companies_cannot_be_reached_through_a_destination(string query)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, await fixture.CreateCompanyAsync())).Client;

        using var response = await client.GetAsync($"/api/destination?{query}");

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest,
            $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static object Data(string name) => new { name, latitude = "1", longitude = "2" };

    private static async Task<Guid> CreateAsync(HttpClient client)
    {
        using var response = await client.SendJsonAsync("POST", "/api/destination", Data("Place"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.ReadJsonAsync()).GetProperty("id").GetGuid();
    }

    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string url, object? body = null)
    {
        using var response = await client.SendJsonAsync(method, url, body);
        return response.StatusCode;
    }

    private Task<Destination> FindAsync(Guid id) =>
        fixture.ExecuteDbAsync(db => db.Destinations.AsNoTracking().SingleAsync(x => x.Id == id));
}
