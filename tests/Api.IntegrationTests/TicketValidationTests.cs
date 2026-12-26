using System.Net;
using System.Text;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class TicketValidationTests(ApiFixture fixture)
{
    private const string PriceMessage = "Price must be between 0 and 1000000000.";
    private const string KindMessage = "Ticket kind must be between 0 and 5.";
    private const string CapacityMessage = "Capacity must be between 1 and 10000.";

    [Theory]
    [InlineData("-1", PriceMessage)]
    [InlineData("-0.001", PriceMessage)]
    [InlineData("1000000000.001", PriceMessage)]
    [InlineData("1000000001", PriceMessage)]
    [InlineData("79228162514264337593543950335", PriceMessage)]
    public Task Price_out_of_range_is_refused(string price, string message) =>
        AssertCreateRefusedAsync($"[{Ticket(price: price)}]", null, message);

    [Theory]
    [InlineData(-1, null, null, 100)]
    [InlineData(-1, 5, 8, 5)]
    [InlineData(6, 5, null, 5)]
    [InlineData(6, 5, 8, 5)] // its own capacity counts, not that of the request
    [InlineData(9, null, 8, 8)]
    [InlineData(101, null, null, 100)]
    public Task Minimum_that_can_never_be_ordered_is_refused(int minimum, int? own, int? all, int limit) =>
        AssertCreateRefusedAsync($"[{Ticket(minimum: minimum, capacity: own)}]", all, MinimumMessage(limit));

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    [InlineData(99)]
    public Task Undefined_kind_is_refused(int kind) =>
        AssertCreateRefusedAsync($"[{Ticket(kind: kind)}]", null, KindMessage);

    [Fact]
    public async Task Every_mistake_gets_its_own_message()
    {
        await AssertCreateRefusedAsync($"[null, {Ticket()}, {Ticket(price: "-1", minimum: -1, kind: 99)}]", null,
            "A ticket type is missing.", PriceMessage, MinimumMessage(100), KindMessage);
        // An invalid capacity says nothing about the minimum
        await AssertCreateRefusedAsync($"[{Ticket(minimum: 1, capacity: 0)}]", null, CapacityMessage);
        await AssertCreateRefusedAsync($"[{Ticket(minimum: -1, capacity: 0)}]", null, CapacityMessage, MinimumMessage(10_000));
    }

    [Theory]
    [InlineData("0", 0, 0, null, null)]
    [InlineData("1000000000", 1, 5, null, null)]
    [InlineData("0.5", 5, 1, 5, 3)]
    [InlineData("1000", 8, 2, null, 8)]
    [InlineData("1000", 9, 3, 9, 8)]
    [InlineData("1000", 100, 4, null, null)]
    public async Task Values_at_the_limits_are_stored(string price, int minimum, int kind, int? own, int? all)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, await fixture.CreateCompanyAsync())).Client;
        var title = $"Tour {Guid.NewGuid():N}";
        var ticket = Ticket(price, minimum, kind, own);

        // The same kind twice stays allowed
        using var response = await PostAsync(client, title, $"[{ticket}, {ticket}]", all);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tour = await fixture.ExecuteDbAsync(db => db.Tours.AsNoTracking().Include(x => x.Tickets).SingleAsync(x => x.Title == title));
        var expected = (decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), minimum, (TicketKind)kind);
        Assert.Equal([expected, expected], tour.Tickets.Select(x => (x.DefaultNetCost, x.MinimumPurchaseQuantity, x.TicketKind)));
    }

    [Theory]
    [InlineData("""{"ticketKindUpdates": [{"ticketKind": 0, "newNetCost": -1}]}""", "Price and number of tickets must not be negative")]
    [InlineData("""{"ticketKindUpdates": [{"ticketKind": 0, "newNetCost": 1000000001}]}""", "Price must be between 0 and 1000000000")]
    [InlineData("""{"ticketKindUpdates": [{"ticketKind": 0, "newNetCost": 5}, {"ticketKind": 1, "newNetCost": 1000000000.001}]}""", "Price must be between 0 and 1000000000")]
    [InlineData("""{"ticketKindUpdates": [null]}""", "A ticket kind update is missing")]
    [InlineData("""{"ticketKindUpdates": [{"ticketKind": 0, "newNetCost": 5}, null]}""", "A ticket kind update is missing")]
    [InlineData("""{"ticketKindUpdates": null}""", null)] // refused by the model binding, which has its own form
    [InlineData("{}", null)]
    public async Task Invalid_price_update_is_refused(string body, string? message)
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId)).Client;
        var tour = await fixture.CreateTourAsync(companyId);
        var before = await fixture.GetDatabaseStateAsync();

        using var response = await client.PutAsync($"/api/tour/scheduleticket/{tour.TourId}", Json(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        if (message is not null) Assert.Equal(message, (await response.ReadJsonAsync()).GetProperty("message").GetString());
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1_000_000_000)]
    public async Task Price_can_be_updated_up_to_the_limits(int price)
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId)).Client;
        var tour = await fixture.CreateTourAsync(companyId);

        using var response = await client.SendJsonAsync("PUT", $"/api/tour/scheduleticket/{tour.TourId}",
            new { ticketKindUpdates = new[] { new { ticketKind = (int)TicketKind.Adult, newNetCost = price } } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(price, await fixture.ExecuteDbAsync(db =>
            db.TicketTypes.Where(x => x.Id == tour.TicketTypeId).Select(x => x.DefaultNetCost).SingleAsync()));
        Assert.Equal(price, await fixture.ExecuteDbAsync(db =>
            db.TourScheduleTicket.Where(x => x.TourScheduleId == tour.ScheduleId).Select(x => x.NetCost).SingleAsync()));
    }

    private async Task AssertCreateRefusedAsync(string tickets, int? capacity, params string[] messages)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, await fixture.CreateCompanyAsync())).Client;
        var before = await fixture.GetDatabaseStateAsync();

        using var response = await PostAsync(client, "Refused", tickets, capacity);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(messages.Order(),
            (await response.ReadJsonAsync()).GetProperty("error").EnumerateArray().Select(x => x.GetString()!).Order());
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
    }

    private static string MinimumMessage(int limit) => $"Minimum purchase quantity must be between 0 and {limit}.";

    private static string Ticket(string price = "1000", int minimum = 1, int kind = 0, int? capacity = null) =>
        $$"""{"defaultNetCost": {{price}}, "minimumPurchaseQuantity": {{minimum}}, "ticketKind": {{kind}}, "capacity": {{Number(capacity)}}}""";

    private Task<HttpResponseMessage> PostAsync(HttpClient client, string title, string tickets, int? capacity)
    {
        var day = fixture.Clock.VietnamToday.AddDays(10).ToString("yyyy-MM-dd");
        return client.PostAsync("/api/tour", Json(
            $$"""{"title": "{{title}}", "openDay": "{{day}}", "closeDay": "{{day}}", "scheduleFrequency": "daily", "about": "About", "capacity": {{Number(capacity)}}, "tickets": {{tickets}}}"""));
    }

    private static string Number(int? value) => value?.ToString() ?? "null";

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");
}
