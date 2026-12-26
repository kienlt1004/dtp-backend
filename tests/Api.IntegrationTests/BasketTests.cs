using System.Net;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class BasketTests(ApiFixture fixture) : IAsyncLifetime
{
    private const int Max = TourScheduleTicket.MaxCapacity;
    private TestUser _user = null!;
    private HttpClient _client = null!;
    private Guid _companyId;

    public async Task InitializeAsync()
    {
        (_user, _client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        _companyId = await fixture.CreateCompanyAsync();
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        return Task.CompletedTask;
    }

    // ---- POST ----

    [Theory]
    [InlineData("unknown schedule", HttpStatusCode.BadRequest)]
    [InlineData("unknown ticket type", HttpStatusCode.BadRequest)]
    [InlineData("ticket type of another tour", HttpStatusCode.BadRequest)]
    [InlineData("deleted", HttpStatusCode.BadRequest)]
    [InlineData("closed", HttpStatusCode.BadRequest)]
    [InlineData("started", HttpStatusCode.Conflict)]
    public async Task Adding_refuses_what_cannot_be_ordered_and_adds_nothing(string problem, HttpStatusCode expected)
    {
        var good = await CreateTourAsync();
        var tour = await CreateTourAsync();
        var bad = problem switch
        {
            "unknown schedule" => tour with { ScheduleId = Guid.NewGuid() },
            "unknown ticket type" => tour with { TicketTypeId = Guid.NewGuid() },
            "ticket type of another tour" => tour with { TicketTypeId = good.TicketTypeId },
            _ => tour
        };
        if (problem == "deleted") await DeleteScheduleAsync(tour);
        if (problem == "started") await StartAsync(tour);
        if (problem == "closed")
            await fixture.ExecuteDbAsync(db => db.Tours.Where(x => x.Id == tour.TourId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));

        Assert.Equal(expected, await PostAsync((good, 1), (bad, 1)));

        Assert.Empty(await GetSavedAsync());
        Assert.Empty(await GetAsync());
    }

    [Fact]
    public async Task Adding_nothing_is_not_an_error_but_a_missing_list_or_item_is()
    {
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync("POST", new { items = Array.Empty<object>() }));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync("POST", new { }));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync("POST", new { items = (object?)null }));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync("POST", new { items = new object?[] { null } }));
        Assert.Empty(await GetSavedAsync());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(Max)]
    [InlineData(int.MaxValue)]
    public async Task Adding_a_wrong_quantity_to_an_item_keeps_the_old_one(int quantity)
    {
        var tour = await CreateTourAsync();
        await AddAsync((tour, 2));

        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync((tour, quantity)));

        Assert.Equal(2, Assert.Single(await GetSavedAsync()).Quantity);
    }

    [Fact]
    public async Task Adding_counts_all_entries_of_the_same_item_up_to_the_limit()
    {
        var tour = await CreateTourAsync();

        await AddAsync((tour, 1), (tour, 2));
        await AddAsync((tour, Max - 3));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync((tour, 1)));

        Assert.Equal(Max, Assert.Single(await GetSavedAsync()).Quantity);
    }

    [Fact]
    public async Task Changing_the_basket_does_not_write_the_schedule()
    {
        var tour = await CreateTourAsync();
        await AddAsync((tour, 1));
        var before = await GetLastModifiedAsync();

        await AddAsync((tour, 1));
        await PutAsync((tour, 5));

        Assert.Equal(before, await GetLastModifiedAsync());

        Task<DateTime?> GetLastModifiedAsync() => fixture.ExecuteDbAsync(db =>
            db.TourSchedules.Where(x => x.Id == tour.ScheduleId).Select(x => x.LastModified).SingleAsync());
    }

    // ---- Users without a basket ----

    [Fact]
    public async Task User_without_a_basket_can_use_every_endpoint()
    {
        // The seeded accounts have none
        await fixture.ExecuteDbAsync(db => db.Baskets.Where(x => x.UserId == _user.Id).ExecuteDeleteAsync());
        var tour = await CreateTourAsync();

        Assert.Empty(await GetAsync());
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync("DELETE", null, $"/{tour.ScheduleId}"));
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync("DELETE", null));
        Assert.Equal(HttpStatusCode.NotFound, await PutStatusAsync((tour, 1)));
        Assert.Empty(await PutAsync((tour, 0)));
        await _client.PlaceOrderAsync(tour);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => AddAsync((tour, 1))));

        Assert.Equal(8, Assert.Single(await GetSavedAsync()).Quantity);
        Assert.Equal(8, Assert.Single(await GetAsync()).Quantity);
    }

    // ---- PUT ----

    [Fact]
    public async Task Update_sets_absolute_quantities_and_answers_with_the_whole_basket()
    {
        var first = await CreateTourAsync();
        var second = await CreateTourAsync();
        var third = await CreateTourAsync();
        var child = first with { TicketTypeId = await AddChildTicketAsync(first) };
        await AddAsync((first, 2), (child, 1), (second, 1), (third, 4));

        using var response = await _client.SendJsonAsync("PUT", "/api/basket", Body((first, 5), (child, 0), (second, 0)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(new[] { (first.TicketTypeId, 5), (third.TicketTypeId, 4) }.Order(),
            Parse(body).Select(x => (x.TicketTypeId, x.Quantity)).Order());
        using var read = await _client.GetAsync("/api/basket");
        Assert.Equal(await read.Content.ReadAsStringAsync(), body);

        // Repeating it changes nothing, and an item that is already gone can be removed again
        Assert.Equal([5, 4], (await PutAsync((first, 5), (child, 0), (second, 0))).Select(x => x.Quantity).OrderDescending());
        Assert.Empty(await PutAsync((first, 0), (third, 0)));
    }

    [Fact]
    public async Task Update_with_one_wrong_item_changes_nothing()
    {
        var first = await CreateTourAsync();
        var second = await CreateTourAsync();
        var missing = await CreateTourAsync();
        await AddAsync((first, 2), (second, 1));

        Assert.Equal(HttpStatusCode.NotFound, await PutStatusAsync((first, 5), (second, 0), (missing, 1)));
        Assert.Equal(HttpStatusCode.NotFound, await PutStatusAsync((first, 5), (second with { TicketTypeId = first.TicketTypeId }, 1)));
        Assert.Equal(HttpStatusCode.NotFound, await PutStatusAsync((first, 5), (first with { ScheduleId = Guid.NewGuid() }, 1)));
        Assert.Equal(HttpStatusCode.BadRequest, await PutStatusAsync((first, 5), (second, -1)));

        Assert.Equal([2, 1], (await GetSavedAsync()).Select(x => x.Quantity).OrderDescending());
    }

    [Fact]
    public async Task Update_refuses_wrong_requests()
    {
        var tour = await CreateTourAsync();
        await AddAsync((tour, 2));

        foreach (var quantity in new[] { -1, int.MinValue, Max + 1, int.MaxValue })
            Assert.Equal(HttpStatusCode.BadRequest, await PutStatusAsync((tour, quantity)));
        Assert.Equal(HttpStatusCode.BadRequest, await PutStatusAsync());
        Assert.Equal(HttpStatusCode.BadRequest, await PutStatusAsync((tour, 1), (tour, 1)));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync("PUT", new { }));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync("PUT", new { items = (object?)null }));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync("PUT", new { items = new object?[] { null } }));
        // Neither 0 nor 1 would be a safe guess
        Assert.Equal(HttpStatusCode.BadRequest,
            await SendAsync("PUT", new { items = new[] { new { tourScheduleId = tour.ScheduleId, ticketTypeId = tour.TicketTypeId } } }));

        Assert.Equal(2, Assert.Single(await GetSavedAsync()).Quantity);
        Assert.Equal(Max, Assert.Single(await PutAsync((tour, Max))).Quantity);
    }

    [Fact]
    public async Task Update_accepts_more_than_the_free_seats_and_reports_it()
    {
        var tour = await CreateTourAsync(capacity: 5);
        await AddAsync((tour, 1));

        var tooMany = Assert.Single(await PutAsync((tour, 6)));
        Assert.Equal((6, 5, true, false), (tooMany.Quantity, tooMany.Available, tooMany.IsAvailable, tooMany.HasAvailable));
        Assert.Equal(HttpStatusCode.Conflict, await OrderAsync(tour, 6));

        var enough = Assert.Single(await PutAsync((tour, 5)));
        Assert.Equal((5, 5, true, true), (enough.Quantity, enough.Available, enough.IsAvailable, enough.HasAvailable));
        Assert.Equal(HttpStatusCode.Created, await OrderAsync(tour, 5));
        // An order removes the items of its schedule
        Assert.Empty(await GetAsync());
    }

    [Fact]
    public async Task Only_the_own_basket_is_changed()
    {
        var (stranger, strangerClient) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = strangerClient;
        var tour = await CreateTourAsync();
        await AddAsync((tour, 2));
        var basketId = await fixture.ExecuteDbAsync(db => db.Baskets.Where(x => x.UserId == _user.Id).Select(x => x.Id).SingleAsync());
        var items = new[] { new { tourScheduleId = tour.ScheduleId, ticketTypeId = tour.TicketTypeId, quantity = 7 } };

        using var unknown = await strangerClient.SendJsonAsync("PUT", "/api/basket", new { id = basketId, basketId, userId = _user.Id, items });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var added = await strangerClient.SendJsonAsync("POST", "/api/basket", new { id = basketId, basketId, userId = _user.Id, items });
        Assert.Equal(HttpStatusCode.NoContent, added.StatusCode);
        using var anonymous = fixture.CreateClient();
        using var refused = await anonymous.SendJsonAsync("PUT", "/api/basket", new { items });
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);

        Assert.Equal(2, Assert.Single(await GetSavedAsync()).Quantity);
        Assert.Equal(7, await fixture.ExecuteDbAsync(db =>
            db.TourBasketItems.Where(x => x.Basket.UserId == stranger.Id).Select(x => x.Quantity).SingleAsync()));
    }

    // ---- What changed since an item was added ----

    [Fact]
    public async Task Price_change_is_reported_until_the_customer_knows_the_new_price()
    {
        var tour = await CreateTourAsync();
        var other = await CreateTourAsync();
        await AddAsync((tour, 1), (other, 1));
        Assert.All(await GetAsync(), x => Assert.Equal((100_000m, (decimal?)100_000m, false), (x.NetCost, x.KnownNetCost, x.IsPriceChanged)));

        await SetPriceAsync(tour, 120_000.50m);
        await AssertPriceAsync(120_000.50m, 100_000, true);
        Assert.False((await GetAsync()).Single(x => x.TicketTypeId == other.TicketTypeId).IsPriceChanged);

        // A new quantity alone does not say that the customer has seen the price
        Assert.True((await PutAsync((tour, 2))).Single(x => x.TicketTypeId == tour.TicketTypeId).IsPriceChanged);
        // The price changed again before the customer agreed to the one before
        await AcknowledgeAsync(110_000);
        await AssertPriceAsync(120_000.50m, 100_000, true);
        await AcknowledgeAsync(120_000.50m);
        await AssertPriceAsync(120_000.50m, 120_000.50m, false);

        // Back to the old price is a change too, and who adds the item again has seen the current one
        await SetPriceAsync(tour, 100_000);
        await AssertPriceAsync(100_000, 120_000.50m, true);
        await AddAsync((tour, 1));
        await AssertPriceAsync(100_000, 100_000, false);

        // The order never uses the price of the basket
        await SetPriceAsync(tour, 90_000);
        var orderId = await _client.PlaceOrderAsync(tour, 3);
        Assert.Equal(270_000, (await fixture.GetBookingAsync(orderId)).NetCost());

        async Task AcknowledgeAsync(decimal knownNetCost)
        {
            using var response = await _client.SendJsonAsync("PUT", "/api/basket", new
            {
                items = new[] { new { tourScheduleId = tour.ScheduleId, ticketTypeId = tour.TicketTypeId, quantity = 2, knownNetCost } }
            });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        async Task AssertPriceAsync(decimal current, decimal known, bool isChanged)
        {
            var item = (await GetAsync()).Single(x => x.TicketTypeId == tour.TicketTypeId);
            Assert.Equal((current, known, isChanged), (item.NetCost, item.KnownNetCost, item.IsPriceChanged));
        }
    }

    [Fact]
    public async Task Item_without_a_saved_price_is_not_reported_as_changed()
    {
        var tour = await CreateTourAsync();
        await AddAsync((tour, 1));
        await fixture.ExecuteDbAsync(db => db.TourBasketItems.Where(x => x.TourScheduleId == tour.ScheduleId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.KnownNetCost, (decimal?)null)));

        var item = Assert.Single(await PutAsync((tour, 2)));

        Assert.Equal((100_000m, null, false), (item.NetCost, item.KnownNetCost, item.IsPriceChanged));
    }

    [Fact]
    public async Task Seats_that_others_took_and_a_start_are_reported()
    {
        using var other = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await CreateTourAsync(capacity: 5, minimumQuantity: 2);
        await AddAsync((tour, 3));
        var item = Assert.Single(await GetAsync());
        Assert.Equal((5, true, true, true, 2), (item.Available, item.IsAvailable, item.HasAvailable, item.IsScheduleAvailable, item.Minimum));

        await other.PlaceOrderAsync(tour, 3);
        item = Assert.Single(await GetAsync());
        Assert.Equal((2, true, false, true), (item.Available, item.IsAvailable, item.HasAvailable, item.IsScheduleAvailable));

        await other.PlaceOrderAsync(tour, 2);
        item = Assert.Single(await GetAsync());
        Assert.Equal((0, false, false, false), (item.Available, item.IsAvailable, item.HasAvailable, item.IsScheduleAvailable));
        // Sold out items can still be added, as before, and changed: seats may become free again
        await AddAsync((tour, 1));
        Assert.Equal(2, Assert.Single(await PutAsync((tour, 2))).Quantity);

        var early = await CreateTourAsync();
        await AddAsync((early, 1));
        await StartAsync(early);
        item = (await PutAsync((early, 2))).Single(x => x.TicketTypeId == early.TicketTypeId);
        Assert.Equal((2, false), (item.Quantity, item.IsScheduleAvailable));
    }

    [Fact]
    public async Task Items_of_deleted_departures_are_hidden_and_removed_with_the_next_change()
    {
        var kept = await CreateTourAsync();
        var deleted = await CreateTourAsync();
        await AddAsync((kept, 1), (deleted, 1));
        await DeleteScheduleAsync(deleted);

        Assert.Equal(kept.ScheduleId, Assert.Single(await GetAsync()).ScheduleId);
        Assert.Equal(2, (await GetSavedAsync()).Count);
        Assert.Equal(HttpStatusCode.NotFound, await PutStatusAsync((deleted, 2)));

        Assert.Equal(3, Assert.Single(await PutAsync((kept, 3), (deleted, 0))).Quantity);
        Assert.Equal(kept.ScheduleId, Assert.Single(await GetSavedAsync()).TourScheduleId);
    }

    [Fact]
    public async Task Item_whose_ticket_is_not_sold_any_more_does_not_break_the_basket()
    {
        var tour = await CreateTourAsync();
        var broken = await CreateTourAsync();
        await AddAsync((tour, 1), (broken, 1));
        // POST used to save ticket types of other tours
        await fixture.ExecuteDbAsync(db => db.TourBasketItems.Where(x => x.TourScheduleId == broken.ScheduleId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TicketTypeId, tour.TicketTypeId)));

        Assert.Equal(tour.ScheduleId, Assert.Single(await GetAsync()).ScheduleId);
        Assert.Equal(tour.ScheduleId, Assert.Single(await PutAsync((tour, 2))).ScheduleId);
    }

    [Fact]
    public async Task Number_of_queries_does_not_depend_on_the_number_of_items()
    {
        await AddAsync((await CreateTourAsync(), 1));
        var one = await fixture.Queries.GetAsync(_client, "/api/basket");
        for (var i = 0; i < 4; i++)
        {
            var tour = await CreateTourAsync();
            await AddAsync((tour, 1), (tour with { TicketTypeId = await AddChildTicketAsync(tour) }, 1));
        }

        var many = await fixture.Queries.GetAsync(_client, "/api/basket");

        Assert.Equal(9, Parse(many.Body).Count);
        Assert.NotEmpty(one.Queries);
        Assert.Equal(one.Queries.Count, many.Queries.Count);
    }

    // ---- Parallel requests ----

    [Fact]
    public async Task Parallel_adds_are_all_counted_once()
    {
        var tours = new[] { await CreateTourAsync(), await CreateTourAsync() };

        for (var round = 1; round <= 3; round++)
        {
            var statuses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => PostAsync((tours[i % 2], 1), (tours[(i + 1) % 2], 2))));

            Assert.All(statuses, x => Assert.Equal(HttpStatusCode.NoContent, x));
            Assert.Equal([30 / 2 * round, 30 / 2 * round], (await GetSavedAsync()).Select(x => x.Quantity));
        }
    }

    [Fact]
    public async Task Parallel_changes_of_any_kind_never_fail()
    {
        var tour = await CreateTourAsync(capacity: Max);
        var other = await CreateTourAsync();

        for (var round = 0; round < 5; round++)
        {
            await PostAsync((tour, 1), (other, 1));
            var requests = Enumerable.Range(0, 3).SelectMany(i => new[]
            {
                PostAsync((tour, 1)), PutStatusAsync((tour, i)), PutStatusAsync((other, 0)), OrderAsync(tour, 1),
                SendAsync("DELETE", null, $"/{tour.ScheduleId}"), SendAsync("DELETE", null)
            }).ToList();
            var reads = Enumerable.Range(0, 3).Select(_ => GetAsync()).ToList();
            await Task.WhenAll(requests);
            await Task.WhenAll(reads);

            // 404: the item was removed by another request
            Assert.All(requests, x => Assert.True(
                x.Result is HttpStatusCode.OK or HttpStatusCode.NoContent or HttpStatusCode.Created or HttpStatusCode.NotFound, $"{x.Result}"));
        }

        await AddAsync((tour, 1), (other, 1));
        var updates = await Task.WhenAll(Enumerable.Range(2, 8).Select(x => PutAsync((tour, x), (other, x))));
        Assert.All(updates, x => Assert.Single(x.Select(item => item.Quantity).Distinct()));
        Assert.Single((await GetSavedAsync()).Select(x => x.Quantity).Distinct());
    }

    // ---- Helpers ----

    private record Item(Guid ScheduleId, Guid TicketTypeId, int Quantity, int Available, bool IsAvailable, bool HasAvailable,
        bool IsScheduleAvailable, decimal NetCost, decimal? KnownNetCost, bool IsPriceChanged, int Minimum);

    private Task<TestTour> CreateTourAsync(int capacity = 100, int minimumQuantity = 1) =>
        fixture.CreateTourAsync(_companyId, capacity: capacity, minimumQuantity: minimumQuantity);

    private static object Body(params (TestTour Tour, int Quantity)[] items) => new
    {
        items = items.Select(x => new { tourScheduleId = x.Tour.ScheduleId, ticketTypeId = x.Tour.TicketTypeId, quantity = x.Quantity })
    };

    private async Task<HttpStatusCode> SendAsync(string method, object? body, string path = "")
    {
        using var response = await _client.SendJsonAsync(method, $"/api/basket{path}", body);
        return response.StatusCode;
    }

    private Task<HttpStatusCode> PostAsync(params (TestTour, int)[] items) => SendAsync("POST", Body(items));

    private async Task AddAsync(params (TestTour, int)[] items) =>
        Assert.Equal(HttpStatusCode.NoContent, await PostAsync(items));

    private Task<HttpStatusCode> PutStatusAsync(params (TestTour, int)[] items) => SendAsync("PUT", Body(items));

    private async Task<List<Item>> PutAsync(params (TestTour, int)[] items)
    {
        using var response = await _client.SendJsonAsync("PUT", "/api/basket", Body(items));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        return Parse(body);
    }

    private async Task<List<Item>> GetAsync()
    {
        using var response = await _client.GetAsync("/api/basket");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {body}");
        return Parse(body);
    }

    private static List<Item> Parse(string body)
    {
        using var json = JsonDocument.Parse(body);
        return json.RootElement.EnumerateArray().SelectMany(schedule => schedule.GetProperty("tickets").EnumerateArray().Select(x => new Item(
            schedule.GetProperty("tourScheduleId").GetGuid(), x.GetProperty("ticketTypeId").GetGuid(), x.GetProperty("quantity").GetInt32(),
            x.GetProperty("availableTicket").GetInt32(), x.GetProperty("isAvailable").GetBoolean(),
            x.GetProperty("hasAvailableTicket").GetBoolean(), schedule.GetProperty("isTourScheduleAvailable").GetBoolean(),
            x.GetProperty("netCost").GetDecimal(),
            x.GetProperty("knownNetCost") is { ValueKind: JsonValueKind.Number } known ? known.GetDecimal() : null,
            x.GetProperty("isPriceChanged").GetBoolean(), x.GetProperty("minimumPurchaseQuantity").GetInt32()))).ToList();
    }

    private Task<List<TourBasketItem>> GetSavedAsync() => fixture.ExecuteDbAsync(db =>
        db.TourBasketItems.AsNoTracking().Where(x => x.Basket.UserId == _user.Id).ToListAsync());

    private async Task<HttpStatusCode> OrderAsync(TestTour tour, int quantity)
    {
        using var response = await _client.SendJsonAsync("POST", "/api/order", TestData.OrderRequest(tour, quantity));
        return response.StatusCode;
    }

    private Task DeleteScheduleAsync(TestTour tour) => fixture.ExecuteDbAsync(db =>
        db.TourSchedules.Where(x => x.Id == tour.ScheduleId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));

    private Task StartAsync(TestTour tour) =>
        fixture.MoveScheduleAsync(tour, fixture.Clock.VietnamToday.AddDays(-1), fixture.Clock.VietnamToday.AddDays(3));

    private Task SetPriceAsync(TestTour tour, decimal price) => fixture.ExecuteDbAsync(db =>
        db.TourScheduleTicket.Where(x => x.TourScheduleId == tour.ScheduleId).ExecuteUpdateAsync(s => s.SetProperty(x => x.NetCost, price)));

    private Task<Guid> AddChildTicketAsync(TestTour tour) => fixture.ExecuteDbAsync(async db =>
    {
        var type = new TicketType(1, 1, TicketKind.Child, tour.TourId);
        db.TicketTypes.Add(type);
        db.TourScheduleTicket.Add(new TourScheduleTicket(1, 100, type.Id, tour.ScheduleId));
        await db.SaveChangesAsync();
        return type.Id;
    });
}
