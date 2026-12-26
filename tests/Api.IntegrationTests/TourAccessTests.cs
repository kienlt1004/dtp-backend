using System.Net;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Domain.DataModel;
using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class TourAccessTests(ApiFixture fixture)
{
    // Created by the Initial migration
    private const string SeededDestinationId = "ae2652fe-39eb-4b7f-818d-4f7a4ecdfe2e";

    public static readonly TheoryData<string, string> Writes = new()
    {
        { "PUT", "tourinfor" },
        { "PUT", "tourdestination" },
        { "DELETE", "tourschedule" },
        { "POST", "addschedule" },
        { "PUT", "scheduleticket" },
        { "PUT", "closetour" }
    };

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task Only_the_owning_company_and_admins_can_change_a_tour(string method, string action)
    {
        var companyId = await fixture.CreateCompanyAsync();
        var otherCompanyId = await fixture.CreateCompanyAsync();
        var tour = await fixture.CreateTourAsync(companyId);

        foreach (var role in new[] { ApplicationRole.OPERATOR, ApplicationRole.MANAGER })
        {
            using var stranger = (await fixture.CreateLoggedInUserAsync(role, otherCompanyId)).Client;
            using var withoutCompany = (await fixture.CreateLoggedInUserAsync(role)).Client;
            var before = await fixture.GetDatabaseStateAsync();

            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(stranger, method, action, tour.TourId));
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(withoutCompany, method, action, tour.TourId));
            Assert.Equal(before, await fixture.GetDatabaseStateAsync());
        }

        foreach (var role in new[] { ApplicationRole.OPERATOR, ApplicationRole.MANAGER, ApplicationRole.ADMIN })
        {
            var ownTour = await fixture.CreateTourAsync(companyId);
            using var allowed = (await fixture.CreateLoggedInUserAsync(role,
                role == ApplicationRole.ADMIN ? null : companyId)).Client;
            var before = await fixture.GetDatabaseStateAsync();

            Assert.Equal(HttpStatusCode.OK, await SendAsync(allowed, method, action, ownTour.TourId));
            Assert.NotEqual(before, await fixture.GetDatabaseStateAsync());
            Assert.Equal(HttpStatusCode.NotFound, await SendAsync(allowed, method, action, Guid.NewGuid()));
        }
    }

    [Fact]
    public async Task Created_tour_belongs_to_the_company_of_the_caller()
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var command = new
        {
            title = $"Tour {Guid.NewGuid():N}",
            openDay = DateTime.UtcNow.Date.AddDays(10),
            closeDay = DateTime.UtcNow.Date.AddDays(11),
            scheduleFrequency = "daily",
            img = Array.Empty<string>(),
            about = "About",
            tickets = new[] { new { defaultNetCost = 1000, minimumPurchaseQuantity = 1, ticketKind = 0 } },
            companyId = Guid.NewGuid()
        };

        using var response = await client.SendJsonAsync("POST", "/api/tour", command);
        using var withoutCompany = await admin.SendJsonAsync("POST", "/api/tour", command);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, withoutCompany.StatusCode);
        var saved = await fixture.ExecuteDbAsync(db => db.Tours.Where(x => x.Title == command.title).ToListAsync());
        Assert.Equal(companyId, Assert.Single(saved).CompanyId);
    }

    [Theory]
    [InlineData("", "At least one ticket type is required.")]
    [InlineData(""", "tickets": null""", "At least one ticket type is required.")]
    [InlineData(""", "tickets": []""", "At least one ticket type is required.")]
    [InlineData(""", "tickets": [null]""", "A ticket type is missing.")]
    [InlineData(""", "tickets": [{"defaultNetCost": 1000, "minimumPurchaseQuantity": 1, "ticketKind": 0}, null]""", "A ticket type is missing.")]
    public async Task Tour_without_ticket_types_cannot_be_created(string tickets, string message)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER,
            await fixture.CreateCompanyAsync())).Client;
        var before = await fixture.GetDatabaseStateAsync();

        using var response = await client.PostAsync("/api/tour", new StringContent(
            $$"""{"title": "Refused", "openDay": "2030-01-01", "closeDay": "2030-01-02", "scheduleFrequency": "daily", "about": "About"{{tickets}}}""",
            System.Text.Encoding.UTF8, "application/json"));

        // Before the assertions, because such a tour breaks other tests
        await fixture.ExecuteDbAsync(async db =>
        {
            db.Tours.RemoveRange(await db.Tours.Include(x => x.Tickets).Include(x => x.TourSchedules)
                .Where(x => x.Title == "Refused" && !x.Tickets.Any()).ToListAsync());
            await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal([message], (await response.ReadJsonAsync()).GetProperty("error").EnumerateArray().Select(x => x.GetString()!));
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Old_tour_without_ticket_types_breaks_nothing(bool hasSchedule)
    {
        var companyId = await fixture.CreateCompanyAsync();
        var normal = await fixture.CreateTourAsync(companyId, price: 70_000);
        using var tourist = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var manager = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var old = new Tour($"Old {Guid.NewGuid():N}", companyId, null, "Description", "CODE", "About", null, null);
        var day = fixture.Clock.VietnamToday.AddDays(20);
        if (hasSchedule) old.TourSchedules.Add(new TourSchedule(old.Id, day, day));
        await fixture.ExecuteDbAsync(async db =>
        {
            db.Tours.Add(old);
            await db.SaveChangesAsync();
        });

        try
        {
            var all = await GetAsync(tourist, "/api/tour");
            Assert.Equal(0, Find(all, old.Id).GetProperty("onlyFromCost").GetDecimal());
            Assert.Equal(70_000, Find(all, normal.TourId).GetProperty("onlyFromCost").GetDecimal());

            var ofCompany = $"(id eq {old.Id} or id eq {normal.TourId})";
            Assert.Equal([old.Id], await GetIdsAsync($"$filter={ofCompany} and onlyFromCost eq 0"));
            Assert.Equal([normal.TourId], await GetIdsAsync($"$filter={ofCompany} and onlyFromCost gt 0"));
            Assert.Equal([old.Id, normal.TourId], await GetIdsAsync($"$filter={ofCompany}&$orderby=onlyFromCost"));
            Assert.Equal([old.Id], await GetIdsAsync($"$filter={ofCompany}&$orderby=onlyFromCost desc&$skip=1&$top=1&$count=true"));

            var detail = (await GetAsync(tourist, $"/api/tour/{old.Id}")).GetProperty("tour");
            Assert.Equal(0, detail.GetProperty("onlyFromCost").GetDecimal());
            Assert.Equal(0, detail.GetProperty("ticketTypes").GetArrayLength());
            Assert.Equal(70_000, (await GetAsync(tourist, $"/api/tour/{normal.TourId}")).GetProperty("tour").GetProperty("onlyFromCost").GetDecimal());

            foreach (var url in new[]
                     {
                         "/api/tour/get", $"/api/tour/tourinfor/{old.Id}", $"/api/tour/tourdestination/{old.Id}",
                         $"/api/tour/scheduleticket/{old.Id}", $"/api/tour/rating/{old.Id}", "/api/tour/filters",
                         "/api/tour/search?sort=PriceAscending&pageSize=100", "/api/tour/search?sort=SoonestDeparture&pageSize=100"
                     })
            {
                await GetAsync(tourist, url);
            }

            await GetAsync(manager, "/api/tour/operator/analys");
            await GetAsync(manager, $"/api/order/tour/{old.Id}");
            await GetAsync(admin, "/api/tour/admin/analys");
            using var schedules = await tourist.GetAsync($"/api/tour/schedule/{old.Id}");
            Assert.Equal(hasSchedule ? HttpStatusCode.OK : HttpStatusCode.NotFound, schedules.StatusCode);

            Assert.Equal(HttpStatusCode.OK, await SendAsync(manager, "PUT", "tourinfor", old.Id));
            Assert.Equal(HttpStatusCode.NotFound, await SendAsync(manager, "PUT", "scheduleticket", old.Id));
            Assert.Equal(HttpStatusCode.OK, await SendAsync(manager, "POST", "addschedule", old.Id));
            await GetAsync(tourist, "/api/tour");
            Assert.Equal(HttpStatusCode.OK, await SendAsync(manager, "DELETE", "tourschedule", old.Id));
            Assert.Equal(HttpStatusCode.OK, await SendAsync(manager, "PUT", "closetour", old.Id));
            Assert.Equal(HttpStatusCode.OK, await SendAsync(manager, "PUT", "closetour", old.Id));
        }
        finally
        {
            await fixture.ExecuteDbAsync(async db =>
            {
                db.ImageUrls.RemoveRange(await db.ImageUrls.Where(x => x.RefId == old.Id).ToListAsync());
                db.Tours.Remove(await db.Tours.Include(x => x.TourSchedules).SingleAsync(x => x.Id == old.Id));
                await db.SaveChangesAsync();
            });
        }

        async Task<List<Guid>> GetIdsAsync(string query)
        {
            var answer = await fixture.Queries.GetAsync(tourist, $"/api/tour?{query}");
            Assert.True(answer.Response.IsSuccessStatusCode, answer.Body);
            Assert.Single(answer.Queries);
            using var json = JsonDocument.Parse(answer.Body);
            return json.RootElement.EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();
        }

        static JsonElement Find(JsonElement tours, Guid id) =>
            Assert.Single(tours.EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);

        static async Task<JsonElement> GetAsync(HttpClient client, string url)
        {
            using var response = await client.GetAsync(url);
            Assert.True(response.IsSuccessStatusCode, $"{url}: {await response.Content.ReadAsStringAsync()}");
            return await response.ReadJsonAsync();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Tours_can_be_created_and_changed_with_and_without_images(int? count)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER,
            await fixture.CreateCompanyAsync())).Client;
        var images = count is null ? null : Enumerable.Range(0, count.Value).Select(x => $"https://media.test/{x}.png").ToArray();
        var expected = (images ?? []).ToList();
        var destinations = new[] { new { destinationId = SeededDestinationId, img = images } };
        var day = fixture.Clock.VietnamToday.AddDays(10);

        using var created = await client.SendJsonAsync("POST", "/api/tour", new
        {
            title = "Images", openDay = day, closeDay = day, scheduleFrequency = "daily", about = "About", img = images,
            destinations, tickets = new[] { new { defaultNetCost = 1000, minimumPurchaseQuantity = 1, ticketKind = 0 } }
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var id = (await created.ReadJsonAsync()).GetProperty("data").GetProperty("id").GetGuid();
        await AssertImagesAsync(expected, expected);

        // Images that are there before the change are replaced, but a tour keeps its own when the request names none
        await fixture.ExecuteDbAsync(async db =>
        {
            db.ImageUrls.Add(new ImageUrl(id, "https://media.test/old.png"));
            db.ImageUrls.Add(new ImageUrl(await db.TourDestinations.Where(x => x.TourId == id).Select(x => x.Id).SingleAsync(),
                "https://media.test/old.png"));
            await db.SaveChangesAsync();
        });
        using var updated = await client.SendJsonAsync("PUT", $"/api/tour/tourinfor/{id}", new { title = "Images", img = images });
        Assert.True(updated.IsSuccessStatusCode, await updated.Content.ReadAsStringAsync());
        using var moved = await client.SendJsonAsync("PUT", $"/api/tour/tourdestination/{id}", new { destinations });
        Assert.True(moved.IsSuccessStatusCode, await moved.Content.ReadAsStringAsync());
        await AssertImagesAsync(images is null ? ["https://media.test/old.png"] : expected, expected);

        async Task AssertImagesAsync(List<string> ofTour, List<string> ofDestination)
        {
            var detail = await GetAsync($"/api/tour/{id}");
            Assert.Equal(ofTour, Urls(detail.GetProperty("tour").GetProperty("imageUrls")));
            Assert.Equal(ofDestination, Urls(Assert.Single(detail.GetProperty("tourDestinations").EnumerateArray()).GetProperty("imageUrls")));
            Assert.Equal(ofTour, Urls((await GetAsync($"/api/tour/tourinfor/{id}")).GetProperty("data").GetProperty("img")));
            Assert.Equal(ofDestination, Urls(Assert.Single((await GetAsync($"/api/tour/tourdestination/{id}"))
                .GetProperty("data").EnumerateArray()).GetProperty("img")));
            var thumbnail = Assert.Single((await GetAsync($"/api/tour?$filter=id eq {id}")).EnumerateArray()).GetProperty("thumbnailUrl").GetString();
            Assert.Equal(ofTour.Count > 0, thumbnail is not null);
        }

        async Task<JsonElement> GetAsync(string url)
        {
            using var response = await client.GetAsync(url);
            Assert.True(response.IsSuccessStatusCode, $"{url}: {await response.Content.ReadAsStringAsync()}");
            return await response.ReadJsonAsync();
        }

        static IEnumerable<string?> Urls(JsonElement urls) => urls.EnumerateArray().Select(x => x.GetString()).Order();
    }

    [Fact]
    public async Task Orders_of_a_tour_are_visible_to_its_company_and_admins()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var tour = await fixture.CreateTourAsync(companyId);
        var tourist = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        await fixture.CreateBookingAsync(tourist.Id, tour, BookingStatus.Paid);

        async Task<int> CountAsync(string role, Guid? company)
        {
            using var client = (await fixture.CreateLoggedInUserAsync(role, company)).Client;
            using var response = await client.GetAsync($"/api/order/tour/{tour.TourId}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.ReadJsonAsync()).GetArrayLength();
        }

        Assert.Equal(1, await CountAsync(ApplicationRole.MANAGER, companyId));
        Assert.Equal(1, await CountAsync(ApplicationRole.ADMIN, null));
        Assert.Equal(0, await CountAsync(ApplicationRole.OPERATOR, await fixture.CreateCompanyAsync()));
        Assert.Equal(0, await CountAsync(ApplicationRole.OPERATOR, null));
    }

    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string action, Guid tourId)
    {
        var from = DateTime.UtcNow.Date.AddDays(1);
        var to = DateTime.UtcNow.Date.AddDays(60);
        object body = action switch
        {
            "tourinfor" => new { title = "Changed", img = new[] { "https://media.test/a.png" } },
            "tourdestination" => new { destinations = new[] { new { destinationId = SeededDestinationId } } },
            "tourschedule" => new { startDay = from.ToString("yyyy-MM-dd"), endDay = to.ToString("yyyy-MM-dd"), remark = "x" },
            "addschedule" => new { openDay = from, closeDay = from, scheduleFrequency = "daily" },
            "scheduleticket" => new { ticketKindUpdates = new[] { new { ticketKind = 0, newNetCost = 5 } } },
            _ => "remark"
        };
        using var response = await client.SendJsonAsync(method, $"/api/tour/{action}/{tourId}", body);
        return response.StatusCode;
    }
}
