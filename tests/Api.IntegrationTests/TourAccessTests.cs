using System.Net;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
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
            companyId = Guid.NewGuid()
        };

        using var response = await client.SendJsonAsync("POST", "/api/tour", command);
        using var withoutCompany = await admin.SendJsonAsync("POST", "/api/tour", command);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, withoutCompany.StatusCode);
        var saved = await fixture.ExecuteDbAsync(db => db.Tours.Where(x => x.Title == command.title).ToListAsync());
        Assert.Equal(companyId, Assert.Single(saved).CompanyId);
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
