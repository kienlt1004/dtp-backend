using System.Net;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Domain.Entities;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class ODataTests(ApiFixture fixture)
{
    [Fact]
    public async Task Lists_can_be_filtered_sorted_and_paged()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var prefix = $"cat{Guid.NewGuid():N}";
        await fixture.ExecuteDbAsync(async db =>
        {
            db.Categories.AddRange(new[] { "b", "c", "a" }.Select(x => new Category { Name = prefix + x }));
            await db.SaveChangesAsync();
        });

        var names = await GetNamesAsync(client,
            $"/api/category?$filter=startswith(name,'{prefix}')&$orderby=name desc&$skip=1&$top=1&$select=name", "name");

        Assert.Equal([prefix + "b"], names);
    }

    [Fact]
    public async Task Projected_lists_can_be_filtered()
    {
        using var client = fixture.CreateClient();
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        await fixture.CreateTourAsync(tour.CompanyId);

        Assert.Equal([tour.TourId.ToString()], await GetNamesAsync(client, $"/api/tour?$filter=id eq {tour.TourId}", "id"));
    }

    private static async Task<List<string?>> GetNamesAsync(HttpClient client, string url, string property)
    {
        using var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var json = await response.ReadJsonAsync();
        var items = json.ValueKind == JsonValueKind.Array ? json : json.GetProperty("value");
        return items.EnumerateArray()
            .Select(x => x.EnumerateObject().Single(p => p.Name.Equals(property, StringComparison.OrdinalIgnoreCase)).Value.GetString())
            .ToList();
    }
}
