using System.Net;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Application.Features.Tour;
using Domain.Constants;
using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class ScheduleCapacityTests(ApiFixture fixture)
{
    [Theory]
    [InlineData(BookingStatus.Submitted, 2)]
    [InlineData(BookingStatus.AwaitingPayment, 2)]
    [InlineData(BookingStatus.Paid, 2)]
    [InlineData(BookingStatus.Completed, 2)]
    [InlineData(BookingStatus.Cancelled, 5)]
    public async Task Every_endpoint_shows_the_same_free_seats(BookingStatus status, int free)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync(), capacity: 5);
        var bookingId = await client.PlaceOrderAsync(tour, 3);
        await fixture.ExecuteDbAsync(db => db.TourBookings.Where(x => x.Id == bookingId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, status)));
        await AddToBasketAsync(client, tour);

        Assert.Equal(free, await GetFreeSeatsAsync(client, tour));
        Assert.Equal(free, (await GetBasketTicketAsync(client)).GetProperty("availableTicket").GetInt32());
        Assert.True(await IsFoundAsync(client, tour, free));
        Assert.False(await IsFoundAsync(client, tour, free + 1));
        Assert.Equal(HttpStatusCode.Conflict, await OrderAsync(client, tour, free + 1));
        Assert.Equal(HttpStatusCode.Created, await OrderAsync(client, tour, free));
        Assert.Equal(0, await GetFreeSeatsAsync(client, tour));
    }

    [Fact]
    public async Task Free_seats_are_never_negative()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync(), capacity: 5);
        await client.PlaceOrderAsync(tour, 3);
        // No endpoint allows this
        await fixture.ExecuteDbAsync(db => db.TourScheduleTicket.Where(x => x.TourScheduleId == tour.ScheduleId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Capacity, 1)));
        await AddToBasketAsync(client, tour);

        Assert.Equal(0, await GetFreeSeatsAsync(client, tour));
        var ticket = await GetBasketTicketAsync(client);
        Assert.Equal(0, ticket.GetProperty("availableTicket").GetInt32());
        Assert.False(ticket.GetProperty("isAvailable").GetBoolean());
        Assert.False(await IsFoundAsync(client, tour, 1));
        Assert.Equal(HttpStatusCode.Conflict, await OrderAsync(client, tour));
    }

    [Theory]
    [InlineData(null, null, 100, 100)]
    [InlineData(30, null, 30, 30)]
    [InlineData(null, 7, 7, 100)]
    [InlineData(30, 7, 7, 30)]
    [InlineData(TourScheduleTicket.MaxCapacity, 1, 1, TourScheduleTicket.MaxCapacity)]
    public async Task New_schedules_get_the_named_capacity_or_the_default(int? all, int? adult, int expectedAdult, int expectedChild)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, await fixture.CreateCompanyAsync())).Client;
        var title = $"Tour {Guid.NewGuid():N}";
        var day = fixture.Clock.VietnamToday.AddDays(10);

        using var created = await client.SendJsonAsync("POST", "/api/tour", CreateTourRequest(title, day,
            WithCapacity(new() { ["defaultNetCost"] = 10, ["minimumPurchaseQuantity"] = 1, ["ticketKind"] = (int)TicketKind.Adult }, adult), all));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var tour = await fixture.ExecuteDbAsync(db => db.Tours.AsNoTracking().Include(x => x.Tickets).SingleAsync(x => x.Title == title));
        Assert.Equal([(day, expectedAdult, expectedChild), (day.AddDays(1), expectedAdult, expectedChild)], await GetCapacitiesAsync());

        // The first of the two days is there already and keeps its capacity
        var request = WithCapacity(new() { ["openDay"] = day.AddDays(1), ["closeDay"] = day.AddDays(2), ["scheduleFrequency"] = "daily" }, all is null ? null : all - 1);
        if (adult is not null) request["ticketCapacities"] = new[] { new { ticketTypeId = TypeId(TicketKind.Adult), capacity = adult + 1 } };
        using var added = await client.SendJsonAsync("POST", $"/api/tour/addschedule/{tour.Id}", request);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var capacities = await GetCapacitiesAsync();
        Assert.Equal((day.AddDays(1), expectedAdult, expectedChild), capacities[1]);
        Assert.Equal((day.AddDays(2), adult + 1 ?? all - 1 ?? 100, all - 1 ?? 100), capacities[2]);
        Assert.Equal(3, capacities.Count);

        Guid TypeId(TicketKind kind) => tour.Tickets.Single(x => x.TicketKind == kind).Id;

        async Task<List<(DateTime, int, int)>> GetCapacitiesAsync() => (await fixture.ExecuteDbAsync(db => db.TourSchedules
                .AsNoTracking().Include(x => x.TourScheduleTickets).Where(x => x.TourId == tour.Id).OrderBy(x => x.OpenDate).ToListAsync()))
            .Select(x => (x.OpenDate!.Value, x.FindTicket(TypeId(TicketKind.Adult))!.Capacity, x.FindTicket(TypeId(TicketKind.Child))!.Capacity))
            .ToList();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(TourScheduleTicket.MaxCapacity + 1)]
    public async Task Capacity_out_of_range_is_refused_everywhere(int capacity)
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        var tour = await fixture.CreateTourAsync(companyId);
        var day = fixture.Clock.VietnamToday.AddDays(40);
        var before = await fixture.GetDatabaseStateAsync();

        var ticket = new Dictionary<string, object?> { ["defaultNetCost"] = 10, ["minimumPurchaseQuantity"] = 1, ["ticketKind"] = 0 };
        await AssertRefusedAsync("POST", "/api/tour", CreateTourRequest("Refused", day, ticket, capacity));
        await AssertRefusedAsync("POST", "/api/tour", CreateTourRequest("Refused", day, WithCapacity(ticket, capacity), null));
        await AssertRefusedAsync("POST", $"/api/tour/addschedule/{tour.TourId}",
            new { openDay = day, closeDay = day, scheduleFrequency = "daily", capacity });
        await AssertRefusedAsync("POST", $"/api/tour/addschedule/{tour.TourId}",
            new { openDay = day, closeDay = day, scheduleFrequency = "daily", ticketCapacities = new[] { new { ticketTypeId = tour.TicketTypeId, capacity } } });
        await AssertRefusedAsync("PUT", $"/api/tour/schedule/{tour.ScheduleId}/capacity", CapacityRequest((tour.TicketTypeId, capacity)));
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        async Task AssertRefusedAsync(string method, string url, object body)
        {
            using var response = await client.SendJsonAsync(method, url, body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal([ScheduleCapacity.RangeMessage],
                (await response.ReadJsonAsync()).GetProperty("error").EnumerateArray().Select(x => x.GetString()!));
        }
    }

    [Fact]
    public async Task Ticket_types_have_to_be_known_and_named_once()
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        var tour = await fixture.CreateTourAsync(companyId);
        var other = await fixture.CreateTourAsync(companyId);
        var day = fixture.Clock.VietnamToday.AddDays(40);
        var before = await fixture.GetDatabaseStateAsync();

        await AssertBothAsync(HttpStatusCode.NotFound, (tour.TicketTypeId, 50), (other.TicketTypeId, 50));
        await AssertBothAsync(HttpStatusCode.NotFound, (Guid.NewGuid(), 50));
        await AssertBothAsync(HttpStatusCode.BadRequest, (tour.TicketTypeId, 50), (tour.TicketTypeId, 60));
        Assert.Equal(HttpStatusCode.BadRequest, (await SetAsync(client, tour.ScheduleId)).Status);
        using var nothing = await client.SendJsonAsync("PUT", $"/api/tour/schedule/{tour.ScheduleId}/capacity", new { });
        Assert.Equal(HttpStatusCode.BadRequest, nothing.StatusCode);
        using var empty = await client.SendJsonAsync("PUT", $"/api/tour/schedule/{tour.ScheduleId}/capacity", new { ticketCapacities = new object?[] { null } });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        async Task AssertBothAsync(HttpStatusCode expected, params (Guid, int)[] tickets)
        {
            Assert.Equal(expected, (await SetAsync(client, tour.ScheduleId, tickets)).Status);
            using var response = await client.SendJsonAsync("POST", $"/api/tour/addschedule/{tour.TourId}", new
            {
                openDay = day, closeDay = day, scheduleFrequency = "daily",
                ticketCapacities = tickets.Select(x => new { ticketTypeId = x.Item1, capacity = x.Item2 })
            });
            Assert.Equal(expected, response.StatusCode);
        }
    }

    [Fact]
    public async Task Only_the_owning_company_and_admins_can_change_the_capacity()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var tour = await fixture.CreateTourAsync(companyId);
        var otherCompanyId = await fixture.CreateCompanyAsync();
        var capacity = 100;

        foreach (var role in new[] { ApplicationRole.OPERATOR, ApplicationRole.MANAGER, ApplicationRole.ADMIN })
        {
            using var allowed = (await fixture.CreateLoggedInUserAsync(role, role == ApplicationRole.ADMIN ? null : companyId)).Client;
            Assert.Equal(HttpStatusCode.OK, (await SetAsync(allowed, tour.ScheduleId, (tour.TicketTypeId, ++capacity))).Status);
            Assert.Equal(capacity, await GetCapacityAsync(tour));
            Assert.Equal(HttpStatusCode.NotFound, (await SetAsync(allowed, Guid.NewGuid(), (tour.TicketTypeId, 5))).Status);
            // The id of the tour is not that of a schedule
            Assert.Equal(HttpStatusCode.NotFound, (await SetAsync(allowed, tour.TourId, (tour.TicketTypeId, 5))).Status);
            if (role == ApplicationRole.ADMIN) continue;

            using var stranger = (await fixture.CreateLoggedInUserAsync(role, otherCompanyId)).Client;
            using var withoutCompany = (await fixture.CreateLoggedInUserAsync(role)).Client;
            Assert.Equal(HttpStatusCode.Forbidden, (await SetAsync(stranger, tour.ScheduleId, (tour.TicketTypeId, 5))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await SetAsync(withoutCompany, tour.ScheduleId, (tour.TicketTypeId, 5))).Status);
        }

        Assert.Equal(capacity, await GetCapacityAsync(tour));
    }

    [Fact]
    public async Task Capacity_can_be_raised_and_lowered_down_to_the_taken_seats()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var companyId = await fixture.CreateCompanyAsync();
        using var manager = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId)).Client;
        var tour = await fixture.CreateTourAsync(companyId, capacity: 5);
        var childId = await AddChildTicketAsync(tour, 8);
        var cancelled = await client.PlaceOrderAsync(tour);
        await client.PlaceOrderAsync(tour, 4);
        Assert.Equal(HttpStatusCode.Conflict, await OrderAsync(client, tour));

        var raised = await SetAsync(manager, tour.ScheduleId, (tour.TicketTypeId, 6));
        Assert.Equal(HttpStatusCode.OK, raised.Status);
        Assert.Equal([(tour.TicketTypeId, 6, 5, 1), (childId, 8, 0, 8)], raised.Body.GetProperty("data").GetProperty("tickets").EnumerateArray()
            .Select(x => (x.GetProperty("ticketTypeId").GetGuid(), x.GetProperty("capacity").GetInt32(),
                x.GetProperty("takenTicket").GetInt32(), x.GetProperty("availableTicket").GetInt32())));

        // One refused ticket type refuses the whole request
        var tooLow = await SetAsync(manager, tour.ScheduleId, (childId, 3), (tour.TicketTypeId, 4));
        Assert.Equal(HttpStatusCode.Conflict, tooLow.Status);
        Assert.Equal("5 tickets of type Adult are already taken", tooLow.Body.GetProperty("message").GetString());
        Assert.Equal((6, 8), (await GetCapacityAsync(tour), await GetCapacityAsync(tour with { TicketTypeId = childId })));

        Assert.Equal(HttpStatusCode.OK, (await SetAsync(manager, tour.ScheduleId, (tour.TicketTypeId, 5))).Status);
        Assert.Equal(HttpStatusCode.Conflict, await OrderAsync(client, tour));

        // A cancelled booking frees its seats
        using var cancel = await client.SendJsonAsync("PUT", $"/api/order/{cancelled}", "x");
        Assert.True(cancel.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(manager, tour.ScheduleId, (tour.TicketTypeId, 4))).Status);
        Assert.Equal(HttpStatusCode.Conflict, await OrderAsync(client, tour));
    }

    [Fact]
    public async Task Changed_capacities_are_logged_with_the_user()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId);
        var tour = await fixture.CreateTourAsync(companyId, capacity: 5);
        var log = new RecordingLoggerProvider();
        await using var factory = new DtpWebApplicationFactory(
            new Dictionary<string, string>(fixture.Settings) { ["Logging:LogLevel:Default"] = "Information" }, x => x.AddSingleton<ILoggerProvider>(log));
        using var manager = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        manager.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        client.Dispose();

        await SetAsync(manager, tour.ScheduleId, (tour.TicketTypeId, 6));
        await SetAsync(manager, tour.ScheduleId, (tour.TicketTypeId, 6));
        await SetAsync(manager, tour.ScheduleId, (tour.TicketTypeId, 0));
        using var byKind = await manager.SendJsonAsync("PUT", $"/api/tour/scheduleticket/{tour.TourId}",
            new { ticketKindUpdates = new[] { new { ticketKind = (int)TicketKind.Adult, newAvailableTicket = 7 } } });

        Assert.Equal(HttpStatusCode.OK, byKind.StatusCode);
        Assert.Equal(new[] { "from 5 to 6", "from 6 to 7" }.Select(x =>
                $"User {user.Id} changed the capacity of ticket type {tour.TicketTypeId} on schedule {tour.ScheduleId} {x}"),
            log.Messages.Where(x => x.Contains("changed the capacity")).Select(x => x.Trim()));
    }

    [Fact]
    public async Task Only_schedules_that_can_still_be_sold_can_be_changed()
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var companyId = await fixture.CreateCompanyAsync();
        var deleted = await fixture.CreateTourAsync(companyId);
        var started = await fixture.CreateTourAsync(companyId);
        var closed = await fixture.CreateTourAsync(companyId);
        await fixture.ExecuteDbAsync(db => db.TourSchedules.Where(x => x.Id == deleted.ScheduleId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));
        await fixture.MoveScheduleAsync(started, fixture.Clock.VietnamToday.AddDays(-1), fixture.Clock.VietnamToday.AddDays(3));
        await fixture.ExecuteDbAsync(db => db.Tours.Where(x => x.Id == closed.TourId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));

        Assert.Equal(HttpStatusCode.NotFound, (await SetAsync(admin, deleted.ScheduleId, (deleted.TicketTypeId, 50))).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await SetAsync(admin, started.ScheduleId, (started.TicketTypeId, 50))).Status);
        // It can be opened again
        Assert.Equal(HttpStatusCode.OK, (await SetAsync(admin, closed.ScheduleId, (closed.TicketTypeId, 50))).Status);
        Assert.Equal((100, 100, 50),
            (await GetCapacityAsync(deleted), await GetCapacityAsync(started), await GetCapacityAsync(closed)));
    }

    [Fact]
    public async Task Parallel_orders_and_lower_capacities_never_oversell()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var companyId = await fixture.CreateCompanyAsync();
        var refusedCapacities = 0;

        for (var round = 0; round < 8; round++)
        {
            var tour = await fixture.CreateTourAsync(companyId, capacity: 12);
            var early = await client.PlaceOrderAsync(tour);

            var orders = Enumerable.Range(0, 16).Select(_ => OrderAsync(client, tour)).ToList();
            var changes = new[] { 9, 6, 4, 8, 3 }.Select(async x => (await SetAsync(admin, tour.ScheduleId, (tour.TicketTypeId, x))).Status).ToList();
            var cancel = client.SendJsonAsync("PUT", $"/api/order/{early}", "x");
            await Task.WhenAll([.. orders, .. changes, cancel]);

            using var cancelled = await cancel;
            Assert.True(cancelled.IsSuccessStatusCode, $"{(int)cancelled.StatusCode}");
            // Anything else, such as 500, would be a deadlock
            Assert.All(orders, x => Assert.True(x.Result is HttpStatusCode.Created or HttpStatusCode.Conflict, $"{x.Result}"));
            Assert.All(changes, x => Assert.True(x.Result is HttpStatusCode.OK or HttpStatusCode.Conflict, $"{x.Result}"));
            refusedCapacities += changes.Count(x => x.Result == HttpStatusCode.Conflict);

            var sold = await fixture.ExecuteDbAsync(db => db.TourBookings
                .Where(x => x.TourScheduleId == tour.ScheduleId && x.Status != BookingStatus.Cancelled)
                .SelectMany(x => x.Tickets).SumAsync(x => x.Quantity));
            Assert.Equal(orders.Count(x => x.Result == HttpStatusCode.Created), sold);
            Assert.InRange(sold, 0, await GetCapacityAsync(tour));
        }

        // Otherwise the requests did not meet each other
        Assert.NotEqual(0, refusedCapacities);
    }

    [Fact]
    public async Task Basket_counts_the_seats_of_all_schedules_at_once()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var companyId = await fixture.CreateCompanyAsync();
        await AddToBasketAsync(client, await fixture.CreateTourAsync(companyId));
        var one = await fixture.Queries.GetAsync(client, "/api/basket");
        for (var i = 0; i < 3; i++) await AddToBasketAsync(client, await fixture.CreateTourAsync(companyId));
        var four = await fixture.Queries.GetAsync(client, "/api/basket");

        using var items = JsonDocument.Parse(four.Body);
        Assert.Equal(4, items.RootElement.GetArrayLength());
        Assert.Equal(one.Queries.Count, four.Queries.Count);
    }

    private static Dictionary<string, object?> WithCapacity(Dictionary<string, object?> body, int? capacity)
    {
        var copy = new Dictionary<string, object?>(body);
        if (capacity is not null) copy["capacity"] = capacity;
        return copy;
    }

    /// <summary>Two days, with the given ticket and one for children without a capacity of its own.</summary>
    private static object CreateTourRequest(string title, DateTime day, Dictionary<string, object?> ticket, int? capacity) => WithCapacity(new()
    {
        ["title"] = title, ["openDay"] = day, ["closeDay"] = day.AddDays(1), ["scheduleFrequency"] = "daily",
        ["img"] = Array.Empty<string>(), ["about"] = "About",
        ["tickets"] = new object[] { ticket, new { defaultNetCost = 5, minimumPurchaseQuantity = 1, ticketKind = (int)TicketKind.Child } }
    }, capacity);

    private static object CapacityRequest(params (Guid Type, int Capacity)[] tickets) =>
        new { ticketCapacities = tickets.Select(x => new { ticketTypeId = x.Type, capacity = x.Capacity }) };

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SetAsync(HttpClient client, Guid scheduleId,
        params (Guid Type, int Capacity)[] tickets)
    {
        using var response = await client.SendJsonAsync("PUT", $"/api/tour/schedule/{scheduleId}/capacity", CapacityRequest(tickets));
        return (response.StatusCode, await response.ReadJsonAsync());
    }

    private Task<int> GetCapacityAsync(TestTour tour) => fixture.ExecuteDbAsync(db => db.TourScheduleTicket
        .Where(x => x.TourScheduleId == tour.ScheduleId && x.TicketTypeId == tour.TicketTypeId).Select(x => x.Capacity).SingleAsync());

    private Task<Guid> AddChildTicketAsync(TestTour tour, int capacity) => fixture.ExecuteDbAsync(async db =>
    {
        var type = new TicketType(1, 1, TicketKind.Child, tour.TourId);
        db.TicketTypes.Add(type);
        db.TourScheduleTicket.Add(new TourScheduleTicket(1, capacity, type.Id, tour.ScheduleId));
        await db.SaveChangesAsync();
        return type.Id;
    });

    private static async Task AddToBasketAsync(HttpClient client, TestTour tour)
    {
        using var response = await client.SendJsonAsync("POST", "/api/basket",
            new { items = new[] { new { tourScheduleId = tour.ScheduleId, ticketTypeId = tour.TicketTypeId, quantity = 1 } } });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<JsonElement> GetBasketTicketAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/basket");
        var item = Assert.Single((await response.ReadJsonAsync()).EnumerateArray());
        return Assert.Single(item.GetProperty("tickets").EnumerateArray());
    }

    private static async Task<int> GetFreeSeatsAsync(HttpClient client, TestTour tour)
    {
        using var response = await client.GetAsync($"/api/tour/scheduleticket/{tour.TourId}");
        var ticket = Assert.Single((await response.ReadJsonAsync()).GetProperty("data").EnumerateArray()
            .SelectMany(x => x.GetProperty("ticketSchedules").EnumerateArray()));
        return ticket.GetProperty("availableTicket").GetInt32();
    }

    private async Task<bool> IsFoundAsync(HttpClient client, TestTour tour, int people)
    {
        var title = await fixture.ExecuteDbAsync(db => db.Tours.Where(x => x.Id == tour.TourId).Select(x => x.Title).SingleAsync());
        using var response = await client.GetAsync($"/api/tour/search?keyword={Uri.EscapeDataString(title)}&people={people}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.ReadJsonAsync()).GetProperty("data").GetProperty("items").GetArrayLength() == 1;
    }

    private static async Task<HttpStatusCode> OrderAsync(HttpClient client, TestTour tour, int quantity = 1)
    {
        using var response = await client.SendJsonAsync("POST", "/api/order", TestData.OrderRequest(tour, quantity));
        return response.StatusCode;
    }
}
