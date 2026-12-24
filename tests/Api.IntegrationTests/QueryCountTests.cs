using System.Net;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Domain.DataModel;
using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

/// <summary>More rows must not mean more queries.</summary>
[Collection(ApiCollection.Name)]
public class QueryCountTests(ApiFixture fixture)
{
    [Theory]
    [InlineData("/api/tour?$filter=id eq {tour}", ApplicationRole.TOURIST, 1)]
    [InlineData("/api/tour/tourdestination/{tour}", ApplicationRole.TOURIST, 2)]
    [InlineData("/api/tour/rating/{tour}", ApplicationRole.TOURIST, 2)]
    [InlineData("/api/tour/admin/analys", ApplicationRole.ADMIN, 3)]
    [InlineData("/api/tour/operator/analys", ApplicationRole.OPERATOR, 3)]
    [InlineData("/api/user/all", ApplicationRole.ADMIN, 1)]
    [InlineData("/api/user/all", ApplicationRole.OPERATOR, 1)]
    [InlineData("/api/wallet/transaction", ApplicationRole.TOURIST, 1)]
    [InlineData("/api/voucher", ApplicationRole.TOURIST, 1)]
    public async Task Number_of_queries_does_not_grow_with_the_rows(string url, string role, int queries)
    {
        var companyId = await fixture.CreateCompanyAsync();
        var (reader, client) = await fixture.CreateLoggedInUserAsync(role, companyId);
        using var _ = client;
        var tour = await fixture.CreateTourAsync(companyId);
        url = url.Replace("{tour}", tour.TourId.ToString());

        await AddRowsAsync(reader, tour);
        var few = await fixture.Queries.GetAsync(client, url);
        for (var i = 0; i < 4; i++) await AddRowsAsync(reader, tour);
        var many = await fixture.Queries.GetAsync(client, url);

        Assert.All(new[] { few, many }, x => Assert.Equal(HttpStatusCode.OK, x.Response.StatusCode));
        Assert.True(many.Body.Length > few.Body.Length || url.EndsWith("analys"), many.Body);
        Assert.Equal((queries, queries), (few.Queries.Count, many.Queries.Count));
    }

    [Fact]
    public async Task Filters_and_pages_reach_the_database()
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        await fixture.FundAsync(user.Id, 1_000);
        await fixture.FundAsync(user.Id, 2_000);

        var users = await fixture.Queries.GetAsync(admin,
            $"/api/user/all?$filter=userName eq '{user.UserName}' and roleName eq 'Tourist' and companyName eq 'N/A'&$top=5");
        var transactions = await fixture.Queries.GetAsync(client, "/api/wallet/transaction?$filter=amount gt 1500&$orderby=createdAt desc&$top=5");

        Assert.Contains(user.Id, users.Body);
        Assert.Contains("2000", transactions.Body);
        Assert.DoesNotContain("1000", transactions.Body);
        Assert.All(new[] { users, transactions }, x => Assert.Contains("LIMIT", Assert.Single(x.Queries).Sql));
    }

    [Fact]
    public async Task Images_belong_to_the_right_rating_and_destination()
    {
        var customer = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        await AddRowsAsync(customer, tour);
        await AddRowsAsync(customer, tour);
        using var client = fixture.CreateClient();

        foreach (var (url, name) in new[] { ("rating", "comment"), ("tourdestination", "destinationName") })
        {
            using var response = await client.GetAsync($"/api/tour/{url}/{tour.TourId}");
            var items = (await response.ReadJsonAsync()).GetProperty("data").EnumerateArray().ToList();
            Assert.Equal(2, items.Count);
            Assert.All(items, x => Assert.Equal([x.GetProperty(name).GetString() + ".png"], x.EnumerateObject()
                .Where(p => p.Value.ValueKind == JsonValueKind.Array).SelectMany(p => p.Value.EnumerateArray())
                .Select(i => i.GetString())));
        }
    }

    [Fact]
    public async Task Transactions_are_private_and_a_missing_wallet_is_not_an_error()
    {
        var (owner, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        var (other, stranger) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        using var __ = stranger;
        await fixture.FundAsync(owner.Id, 1_000);
        var id = await fixture.ExecuteDbAsync(db => db.Transactions.Where(x => x.Wallet.UserId == owner.Id).Select(x => x.Id).SingleAsync());

        Assert.Equal(HttpStatusCode.OK, await GetStatusAsync(client));
        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync(stranger));

        await fixture.ExecuteDbAsync(db => db.Wallets.Where(x => x.UserId == other.Id).ExecuteDeleteAsync());
        Assert.Equal(HttpStatusCode.NotFound, await GetStatusAsync(stranger));
        var history = await fixture.Queries.GetAsync(stranger, "/api/wallet/transaction");
        Assert.Equal((HttpStatusCode.OK, "[]"), (history.Response.StatusCode, history.Body));

        async Task<HttpStatusCode> GetStatusAsync(HttpClient reader) =>
            (await fixture.Queries.GetAsync(reader, $"/api/wallet/transaction/{id}")).Response.StatusCode;
    }

    [Fact]
    public async Task Operator_sees_only_the_managers_of_its_company()
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var owner = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        using var withoutCompany = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR)).Client;
        var manager = await fixture.CreateUserAsync(ApplicationRole.MANAGER, companyId);
        await fixture.CreateUserAsync(ApplicationRole.MANAGER, await fixture.CreateCompanyAsync());

        using var response = await owner.GetAsync("/api/user/all");
        var user = Assert.Single((await response.ReadJsonAsync()).EnumerateArray());

        Assert.Equal((manager.Id, ApplicationRole.MANAGER), (user.GetProperty("id").GetString(), user.GetProperty("roleName").GetString()));
        Assert.Equal(["id", "userName", "email", "companyName", "roleName", "isActive"], user.EnumerateObject().Select(x => x.Name));
        Assert.Equal("[]", await withoutCompany.GetStringAsync("/api/user/all"));
    }

    [Theory]
    [InlineData("/api/tour")]
    [InlineData("/api/user/all")]
    [InlineData("/api/company")]
    [InlineData("/api/category")]
    [InlineData("/api/voucher")]
    [InlineData("/api/wallet/transaction")]
    public async Task More_than_the_highest_top_is_a_bad_request(string url)
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;

        using var allowed = await admin.GetAsync($"{url}?$top={DependencyInjection.MaxTop}");
        using var tooMany = await admin.GetAsync($"{url}?$top={DependencyInjection.MaxTop + 1}");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest), (allowed.StatusCode, tooMany.StatusCode));
    }

    /// <summary>One more row for every list of the test above.</summary>
    private async Task AddRowsAsync(TestUser reader, TestTour tour)
    {
        await fixture.CreateUserAsync(ApplicationRole.MANAGER, tour.CompanyId);
        await fixture.FundAsync(reader.Id, 1_000);
        var otherTour = await fixture.CreateTourAsync(tour.CompanyId);
        await fixture.CreateBookingAsync(reader.Id, otherTour, BookingStatus.Paid);
        var bookingId = await fixture.CreateBookingAsync(reader.Id, tour, BookingStatus.Completed);
        await fixture.ExecuteDbAsync(async db =>
        {
            var name = $"row{Guid.NewGuid():N}";
            var rating = new Rating(tour.TourId, reader.Id, 5, name, bookingId);
            var destination = new Destination { Name = name, Latitude = "1", Longitude = "1" };
            db.Ratings.Add(rating);
            db.Destinations.Add(destination);
            var stop = new TourDestination(tour.TourId, destination.Id, TimeSpan.Zero, TimeSpan.Zero, 1, 0);
            db.TourDestinations.Add(stop);
            db.ImageUrls.AddRange(new ImageUrl(rating.Id, $"{name}.png"), new ImageUrl(stop.Id, $"{name}.png"));
            db.Voucher.Add(new Domain.ValueObject.Voucher(1, 0, fixture.Clock.VietnamNow.AddDays(1), 1, name, fixture.Clock.GetUtcNow()));
            db.TourSchedules.Add(new TourSchedule(tour.TourId, fixture.Clock.VietnamToday, fixture.Clock.VietnamToday));
            await db.SaveChangesAsync();
        });
    }
}
