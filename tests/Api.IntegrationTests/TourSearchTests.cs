using System.Net;
using System.Text;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Application.Features.Tour.Queries;
using Domain.Constants;
using Domain.DataModel;
using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

/// <summary>Each test has a category of its own, because the tests share the database.</summary>
[Collection(ApiCollection.Name)]
public class TourSearchTests(ApiFixture fixture) : IAsyncLifetime
{
    private sealed record TicketSpec(TicketKind Kind, decimal Price, int Capacity = 10, int Minimum = 1);

    private sealed record Departure(DateTime? Day, params TicketSpec[] Tickets);

    private sealed record Page(List<JsonElement> Items, int Number, int PageSize, int TotalCount, int TotalPages)
    {
        public List<string> Titles => Items.Select(x => x.GetProperty("title").GetString()!).ToList();
    }

    private readonly Category _category = new() { Name = $"Category{Guid.NewGuid():N}" };
    private Guid _companyId;
    private HttpClient _client = null!;

    private DateTime Today => fixture.Clock.VietnamToday;

    public async Task InitializeAsync()
    {
        _companyId = await fixture.CreateCompanyAsync();
        _client = fixture.CreateClient();
        await fixture.ExecuteDbAsync(async db =>
        {
            db.Categories.Add(_category);
            await db.SaveChangesAsync();
        });
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Visitor_gets_everything_that_a_result_shows()
    {
        var tour = await AddTourAsync("Shown", ["First", "Second", "First"],
            new Departure(Today.AddDays(9), Adult(70_000)), new Departure(Today.AddDays(5), Adult(90_000), Child(80_000)));
        await RateAsync(tour, 5, 4);
        await fixture.ExecuteDbAsync(async db =>
        {
            db.ImageUrls.Add(new ImageUrl(tour.TourId, "https://media.test/shown.png"));
            await db.SaveChangesAsync();
        });

        using var response = await _client.GetAsync($"/api/tour/search?categoryIds={_category.Id}");
        var body = await response.ReadJsonAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["success", "message", "data"], Names(body));
        var data = body.GetProperty("data");
        Assert.Equal(["items", "page", "pageSize", "totalCount", "totalPages"], Names(data));
        var item = Assert.Single(data.GetProperty("items").EnumerateArray());
        Assert.Equal(["id", "title", "thumbnailUrl", "companyName", "category", "destinations", "avgStar", "totalRating", "price", "nextOpenDate"],
            Names(item));
        Assert.Equal(tour.TourId, item.GetProperty("id").GetGuid());
        Assert.Equal("https://media.test/shown.png", item.GetProperty("thumbnailUrl").GetString());
        Assert.StartsWith("company", item.GetProperty("companyName").GetString());
        Assert.Equal((_category.Id, _category.Name),
            (item.GetProperty("category").GetProperty("id").GetGuid(), item.GetProperty("category").GetProperty("name").GetString()));
        Assert.Equal(["First", "Second"], item.GetProperty("destinations").EnumerateArray().Select(x => x.GetProperty("name").GetString()));
        Assert.Equal((4.5, 2), (item.GetProperty("avgStar").GetDouble(), item.GetProperty("totalRating").GetInt32()));
        Assert.Equal(70_000, item.GetProperty("price").GetDecimal());
        Assert.Equal($"{Today.AddDays(5):yyyy-MM-dd}T00:00:00", item.GetProperty("nextOpenDate").GetString());

        static IEnumerable<string> Names(JsonElement element) => element.EnumerateObject().Select(x => x.Name);
    }

    [Fact]
    public async Task Tour_without_category_destination_image_and_rating_is_found()
    {
        var tour = await fixture.CreateTourAsync(_companyId);
        var title = await fixture.ExecuteDbAsync(db => db.Tours.Where(x => x.Id == tour.TourId).Select(x => x.Title).SingleAsync());

        using var response = await _client.GetAsync($"/api/tour/search?keyword={Uri.EscapeDataString(title)}");
        var item = Assert.Single((await response.ReadJsonAsync()).GetProperty("data").GetProperty("items").EnumerateArray());

        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (item.GetProperty("category").ValueKind, item.GetProperty("thumbnailUrl").ValueKind));
        Assert.Equal((0, 0), (item.GetProperty("destinations").GetArrayLength(), item.GetProperty("totalRating").GetInt32()));
    }

    [Fact]
    public async Task Only_tours_that_can_be_booked_are_found()
    {
        var day = Today.AddDays(5);
        await AddTourAsync("Open", [], new Departure(day, Adult(1)));
        await AddTourAsync("Started", [], new Departure(Today.AddDays(-1), Adult(1)));
        await AddTourAsync("Without date", [], new Departure(null, Adult(1)));
        await AddTourAsync("Without schedule", []);
        await AddTourAsync("Without tickets", [], new Departure(day));
        await AddTourAsync("No seats", [], new Departure(day, new TicketSpec(TicketKind.Adult, 1, 0)));
        await AddTourAsync("Fewer seats than the minimum", [], new Departure(day, new TicketSpec(TicketKind.Adult, 1, 3, 4)));

        var deletedTour = await AddTourAsync("Deleted", [], new Departure(day, Adult(1)));
        var deletedSchedule = await AddTourAsync("Deleted schedule", [], new Departure(day, Adult(1)));
        var deletedTicket = await AddTourAsync("Deleted ticket", [], new Departure(day, Adult(1)));
        var unlicensed = await fixture.CreateCompanyAsync();
        await AddTourAsync("Unlicensed", unlicensed, [], new Departure(day, Adult(1)));
        var deletedCompany = await fixture.CreateCompanyAsync();
        await AddTourAsync("Deleted company", deletedCompany, [], new Departure(day, Adult(1)));
        await fixture.ExecuteDbAsync(async db =>
        {
            await db.Tours.Where(x => x.Id == deletedTour.TourId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
            await db.TourSchedules.Where(x => x.TourId == deletedSchedule.TourId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
            await db.TourScheduleTicket.Where(x => x.TourScheduleId == deletedTicket.ScheduleId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
            await db.Companies.Where(x => x.Id == unlicensed).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CompanyStatus.Pending));
            await db.Companies.Where(x => x.Id == deletedCompany).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
        });

        await AssertFoundAsync("", "Open");
    }

    [Fact]
    public async Task Closed_tour_disappears_at_once()
    {
        var tour = await AddTourAsync("Closing", [], new Departure(Today.AddDays(5), Adult(1)));
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        await AssertFoundAsync("", "Closing");

        using var response = await admin.SendJsonAsync("PUT", $"/api/tour/closetour/{tour.TourId}", "remark");
        Assert.True(response.IsSuccessStatusCode);

        await AssertFoundAsync("");
    }

    [Fact]
    public async Task Seats_follow_the_orders()
    {
        var tour = await AddTourAsync("Popular", [], new Departure(Today.AddDays(10), new TicketSpec(TicketKind.Adult, 1000, 5)));
        using var customer = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;

        var orderId = await customer.PlaceOrderAsync(tour, 3);
        await AssertFoundAsync("people=2", "Popular");
        await AssertFoundAsync("people=3");
        await customer.PlaceOrderAsync(tour, 2);
        await AssertFoundAsync("");

        using var cancelled = await customer.SendJsonAsync("PUT", $"/api/order/{orderId}", "remark");
        Assert.True(cancelled.IsSuccessStatusCode, await cancelled.Content.ReadAsStringAsync());
        await AssertFoundAsync("people=3", "Popular");
        await AssertFoundAsync("people=4");
    }

    [Fact]
    public async Task Same_departure_has_to_satisfy_every_filter()
    {
        var early = Today.AddDays(5);
        var late = Today.AddDays(20);
        await AddTourAsync("Mixed", [],
            new Departure(early, new TicketSpec(TicketKind.Adult, 100, 2)), new Departure(late, new TicketSpec(TicketKind.Adult, 500, 10)));

        await AssertFoundAsync(Dates(early, early) + "&people=2&maxPrice=100", "Mixed");
        await AssertFoundAsync(Dates(late, late) + "&people=10&minPrice=500", "Mixed");
        await AssertFoundAsync(Dates(early, early) + "&people=3");
        await AssertFoundAsync(Dates(early, early) + "&minPrice=200");
        await AssertFoundAsync(Dates(late, late) + "&maxPrice=200");
        await AssertFoundAsync("people=3&maxPrice=200");
        await AssertFoundAsync("minPrice=200&maxPrice=400");

        // The answer is about the departures that match
        var item = Assert.Single((await SearchAsync("people=3")).Items);
        Assert.Equal(500, item.GetProperty("price").GetDecimal());
        Assert.StartsWith($"{late:yyyy-MM-dd}", item.GetProperty("nextOpenDate").GetString());
    }

    [Fact]
    public async Task Price_is_that_of_the_cheapest_ticket_with_enough_seats()
    {
        await AddTourAsync("Family", [], new Departure(Today.AddDays(5),
            new TicketSpec(TicketKind.Adult, 300, 10), new TicketSpec(TicketKind.Child, 100, 1)));

        Assert.Equal(100, await PriceAsync(""));
        Assert.Equal(300, await PriceAsync("people=2"));
        await AssertFoundAsync("minPrice=100&maxPrice=100", "Family");
        await AssertFoundAsync("minPrice=101");
        await AssertFoundAsync("people=2&minPrice=300&maxPrice=300", "Family");
        await AssertFoundAsync("maxPrice=99");

        async Task<decimal> PriceAsync(string query) =>
            Assert.Single((await SearchAsync(query)).Items).GetProperty("price").GetDecimal();
    }

    [Theory]
    [InlineData(TicketKind.Adult, 1, 6, 6)]
    [InlineData(TicketKind.PerGroupOfThree, 1, 2, 6)]
    [InlineData(TicketKind.PerGroupOfFive, 1, 2, 10)]
    [InlineData(TicketKind.PerGroupOfSeven, 1, 1, 7)]
    [InlineData(TicketKind.PerGroupOfTen, 1, 3, 30)]
    [InlineData(TicketKind.PerGroupOfThree, 2, 2, 6)]
    public async Task Group_ticket_has_room_for_its_group(TicketKind kind, int minimum, int capacity, int people)
    {
        await AddTourAsync("Group", [], new Departure(Today.AddDays(5), new TicketSpec(kind, 1000, capacity, minimum)));

        await AssertFoundAsync("people=1", "Group");
        await AssertFoundAsync($"people={people}", "Group");
        await AssertFoundAsync($"people={people + 1}");
    }

    [Fact]
    public async Task Days_are_those_of_vietnam()
    {
        var day = Today.AddDays(40);
        await AddTourAsync("Midnight", [], new Departure(day, Adult(1)));

        await AssertFoundAsync(Dates(day, day), "Midnight");
        await AssertFoundAsync(Dates(null, day.AddDays(-1)));
        await AssertFoundAsync(Dates(day.AddDays(1), null));
        await AssertFoundAsync(Dates(day, null), "Midnight");
        await AssertFoundAsync(Dates(null, day), "Midnight");

        using (fixture.Clock.StopAt(day.AddSeconds(-1))) await AssertFoundAsync("", "Midnight");
        // PlaceOrder accepts exactly midnight as well
        using (fixture.Clock.StopAt(day)) await AssertFoundAsync("", "Midnight");
        using (fixture.Clock.StopAt(day.AddSeconds(1)))
        {
            await AssertFoundAsync("");
            await AssertFoundAsync(Dates(day, day));
        }
    }

    [Theory]
    [InlineData("da nang")]
    [InlineData("đà nẵng")]
    [InlineData("ĐÀ NẴNG")]
    [InlineData("Đa nang")]
    [InlineData("  nẵng   DA ")]
    [InlineData("hoi")]
    [InlineData("dao da nang")]
    [InlineData("đảo bien")]
    public async Task Keyword_works_with_and_without_accents(string keyword)
    {
        await AddTourAsync("Biển Đà Nẵng", ["Hội An", "Đảo Lý Sơn"], new Departure(Today.AddDays(5), Adult(1)));
        await AddTourAsync("Hà Nội", ["Sa Pa"], new Departure(Today.AddDays(5), Adult(1)));

        // The same letters typed as base letter and separate accent have to work as well
        await AssertFoundAsync($"keyword={Uri.EscapeDataString(keyword)}", "Biển Đà Nẵng");
        await AssertFoundAsync($"keyword={Uri.EscapeDataString(keyword.Normalize(NormalizationForm.FormD))}", "Biển Đà Nẵng");
    }

    [Fact]
    public async Task Keyword_finds_title_destination_category_and_company()
    {
        var companyName = await fixture.ExecuteDbAsync(db => db.Companies.Where(x => x.Id == _companyId).Select(x => x.Name).SingleAsync());
        await AddTourAsync("Alpha", ["Dinh Độc Lập"], new Departure(Today.AddDays(5), Adult(1)));
        await AddTourAsync("Beta", [], new Departure(Today.AddDays(5), Adult(1)));

        await AssertFoundAsync("keyword=alph", "Alpha");
        await AssertFoundAsync("keyword=doc lap", "Alpha");
        await AssertFoundAsync("keyword=alpha beta");
        await AssertFoundAsync($"keyword={companyName}&sort=priceAscending", "Alpha", "Beta");
        await AssertFoundAsync($"keyword={_category.Name.ToUpperInvariant()} dinh", "Alpha");
        await AssertFoundAsync($"keyword={companyName} beta", "Beta");
        await AssertFoundAsync("keyword=%20%20", "Alpha", "Beta");
    }

    [Theory]
    [InlineData("100%", "Giảm 100% giá")]
    [InlineData("a_b", "Tour a_b")]
    [InlineData("wow!", "Wow! Tour")]
    [InlineData(@"c\d", @"Tour c\d")]
    [InlineData("it's", "It's a tour")]
    [InlineData("' OR 1=1 -- ", null)]
    [InlineData("%", "Giảm 100% giá")]
    [InlineData("_", "Tour a_b")]
    [InlineData("\uFFFE\0", null)]
    public async Task Special_characters_are_only_characters(string keyword, string? title)
    {
        foreach (var name in new[] { "Giảm 100% giá", "Tour a_b", "Tour axb", "Wow! Tour", @"Tour c\d", "It's a tour", "Tour 1000" })
            await AddTourAsync(name, [], new Departure(Today.AddDays(5), Adult(1)));

        await AssertFoundAsync($"keyword={Uri.EscapeDataString(keyword)}", title is null ? [] : [title]);
    }

    [Fact]
    public async Task Filters_by_destination_category_and_rating()
    {
        var good = await AddTourAsync("Good", ["North", "South"], new Departure(Today.AddDays(5), Adult(1)));
        var bad = await AddTourAsync("Bad", ["South"], new Departure(Today.AddDays(5), Adult(2)));
        await AddTourAsync("Unrated", [], new Departure(Today.AddDays(5), Adult(3)));
        await RateAsync(good, 5, 4);
        await RateAsync(bad, 2);
        var ids = await fixture.ExecuteDbAsync(db => db.TourDestinations
            .Where(x => x.TourId == good.TourId || x.TourId == bad.TourId)
            .Select(x => new { x.TourId, x.Destination.Name, x.DestinationId }).ToListAsync());
        var north = ids.Single(x => x.Name == "North").DestinationId;
        var badSouth = ids.Single(x => x.TourId == bad.TourId).DestinationId;

        await AssertFoundAsync($"destinationIds={north}", "Good");
        await AssertFoundAsync($"destinationIds={north}&destinationIds={badSouth}", "Good", "Bad");
        await AssertFoundAsync($"destinationIds={Guid.NewGuid()}");
        await AssertFoundAsync("minRating=4.5", "Good");
        await AssertFoundAsync("minRating=4.6");
        await AssertFoundAsync("minRating=2", "Good", "Bad");
        await AssertFoundAsync("minRating=0", "Good", "Bad", "Unrated");
        await AssertFoundAsync($"minRating=2&destinationIds={badSouth}&people=2&maxPrice=2&keyword=south", "Bad");

        using var other = await _client.GetAsync($"/api/tour/search?categoryIds={Guid.NewGuid()}");
        Assert.Equal(0, (await other.ReadJsonAsync()).GetProperty("data").GetProperty("totalCount").GetInt32());
        using var both = await _client.GetAsync($"/api/tour/search?categoryIds={Guid.NewGuid()}&categoryIds={_category.Id}");
        Assert.Equal(3, (await both.ReadJsonAsync()).GetProperty("data").GetProperty("totalCount").GetInt32());
    }

    [Theory]
    [InlineData("", "C", "B", "A")]
    [InlineData("newest", "C", "B", "A")]
    [InlineData("priceAscending", "B", "C", "A")]
    [InlineData("PriceDescending", "A", "C", "B")]
    [InlineData("rating", "A", "B", "C")]
    [InlineData("soonestDeparture", "C", "A", "B")]
    public async Task Sorts(string sort, params string[] expected)
    {
        var a = await AddTourAsync("A", [], new Departure(Today.AddDays(6), Adult(300)));
        var b = await AddTourAsync("B", [], new Departure(Today.AddDays(7), Adult(100)));
        var c = await AddTourAsync("C", [], new Departure(Today.AddDays(5), Adult(200)));
        // The same average, but more of them
        await RateAsync(a, 4, 4);
        await RateAsync(b, 4);
        foreach (var (tour, hour) in new[] { (a, 1), (b, 2), (c, 3) })
        {
            var createdAt = new DateTime(2026, 1, 1, hour, 0, 0, DateTimeKind.Utc);
            await fixture.ExecuteDbAsync(db => db.Tours.Where(x => x.Id == tour.TourId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, createdAt)));
        }

        Assert.Equal(expected, (await SearchAsync(sort == "" ? "" : $"sort={sort}")).Titles);
    }

    [Theory]
    [InlineData(TourSort.Newest)]
    [InlineData(TourSort.PriceAscending)]
    [InlineData(TourSort.PriceDescending)]
    [InlineData(TourSort.Rating)]
    [InlineData(TourSort.SoonestDeparture)]
    public async Task Pages_neither_repeat_nor_miss_tours_with_equal_values(TourSort sort)
    {
        var names = Enumerable.Range(1, 7).Select(x => $"Same {x}").ToList();
        foreach (var name in names) await AddTourAsync(name, [], new Departure(Today.AddDays(5), Adult(100)));
        var createdAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await fixture.ExecuteDbAsync(db => db.Tours.Where(x => x.CategoryId == _category.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, createdAt)));

        var pages = new List<Page>();
        for (var i = 1; i <= 4; i++) pages.Add(await SearchAsync($"sort={sort}&pageSize=3&page={i}"));

        Assert.Equal([3, 3, 1, 0], pages.Select(x => x.Items.Count));
        Assert.All(pages, x => Assert.Equal((3, 7, 3), (x.PageSize, x.TotalCount, x.TotalPages)));
        Assert.Equal([1, 2, 3, 4], pages.Select(x => x.Number));
        Assert.Equal(names, pages.SelectMany(x => x.Titles).Order());
        Assert.Equal((await SearchAsync($"sort={sort}")).Titles, pages.SelectMany(x => x.Titles));
    }

    [Theory]
    [InlineData("minPrice=2&maxPrice=1", "Minimum price must not be higher than the maximum price.")]
    [InlineData("minPrice=-1", "Minimum price must not be negative.")]
    [InlineData("maxPrice=-1", "Maximum price must not be negative.")]
    [InlineData("fromDate=2027-01-02&toDate=2027-01-01", "From date must not be after the to date.")]
    [InlineData("toDate=9999-12-31", "To date is too far away.")]
    [InlineData("people=0", "People must be between 1 and 1000.")]
    [InlineData("people=1001", "People must be between 1 and 1000.")]
    [InlineData("minRating=5.1", "Minimum rating must be between 0 and 5.")]
    [InlineData("minRating=NaN", "Minimum rating must be between 0 and 5.")]
    [InlineData("page=0", "Page must be between 1 and 100000.")]
    [InlineData("page=2147483647", "Page must be between 1 and 100000.")]
    [InlineData("pageSize=0", "Page size must be between 1 and 100.")]
    [InlineData("pageSize=101", "Page size must be between 1 and 100.")]
    [InlineData("keyword=a b c d e f g h i j k", "Keyword must not exceed 10 words.")]
    [InlineData("page=0&pageSize=0", "Page must be between 1 and 100000.", "Page size must be between 1 and 100.")]
    public async Task Invalid_values_are_refused(string query, params string[] errors)
    {
        var answer = await fixture.Queries.GetAsync(_client, $"/api/tour/search?{query}");
        using var json = JsonDocument.Parse(answer.Body);

        Assert.Equal(HttpStatusCode.BadRequest, answer.Response.StatusCode);
        Assert.Equal(errors, json.RootElement.GetProperty("error").EnumerateArray().Select(x => x.GetString()));
        Assert.Empty(answer.Queries);
    }

    [Fact]
    public async Task Long_lists_and_unreadable_values_are_refused()
    {
        var ids = string.Join('&', Enumerable.Range(0, 51).Select(_ => $"destinationIds={Guid.NewGuid()}"));
        string[] queries =
        [
            ids, ids.Replace("destination", "category"), $"keyword={new string('x', 101)}", "sort=unknown", "sort=99", "page=x",
            "fromDate=tomorrow", "categoryIds=x", "maxPrice=1e999"
        ];

        foreach (var query in queries)
        {
            using var response = await _client.GetAsync($"/api/tour/search?{query}");
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{query}: {response.StatusCode}");
        }

        await AssertFoundAsync(ids[..ids.LastIndexOf('&')]);
        await AssertFoundAsync("page=100000&pageSize=100");
    }

    [Fact]
    public async Task Number_of_queries_does_not_depend_on_the_results_and_nothing_is_cached()
    {
        var url = $"/api/tour/search?categoryIds={_category.Id}&keyword=many&sort=rating&minRating=0&people=2";
        await AddAsync();
        var few = await fixture.Queries.GetAsync(_client, url);
        for (var i = 0; i < 5; i++) await AddAsync();
        var many = await fixture.Queries.GetAsync(_client, url);
        var again = await fixture.Queries.GetAsync(_client, url);

        Assert.Equal([4, 4, 4], new[] { few, many, again }.Select(x => x.Queries.Count));
        Assert.True(many.Body.Length > few.Body.Length * 4);
        Assert.Contains("LIMIT", many.Queries[1].Sql);

        async Task AddAsync() => await RateAsync(await AddTourAsync("Many", ["One", "Two"],
            new Departure(Today.AddDays(5), Adult(1)), new Departure(Today.AddDays(6), Adult(1))), 5, 4);
    }

    [Fact]
    public async Task Filters_are_what_visible_tours_use()
    {
        var id = Guid.NewGuid().ToString("N");
        // Without a departure: free seats do not matter here
        await AddTourAsync("Shown", [$"Đ{id}", $"C{id}", $"Deleted{id}"]);
        await AddTourAsync("Shown too", [$"E{id}", $"Z{id}"]);
        var deletedTour = await AddTourAsync("Deleted tour", [$"DeletedTour{id}"]);
        var unlicensed = await fixture.CreateCompanyAsync();
        await AddTourAsync("Unlicensed", unlicensed, [$"Unlicensed{id}"]);
        var deletedCompany = await fixture.CreateCompanyAsync();
        await AddTourAsync("Deleted company", deletedCompany, [$"DeletedCompany{id}"]);
        await fixture.ExecuteDbAsync(async db =>
        {
            db.Destinations.Add(new Destination { Name = $"Unused{id}", Latitude = "1", Longitude = "1" });
            db.Categories.Add(new Category { Name = $"Unused{id}" });
            await db.SaveChangesAsync();
            await db.Destinations.Where(x => x.Name == $"Deleted{id}").ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
            await db.Tours.Where(x => x.Id == deletedTour.TourId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
            await db.Companies.Where(x => x.Id == unlicensed).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CompanyStatus.Pending));
            await db.Companies.Where(x => x.Id == deletedCompany).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
        });

        var answer = await fixture.Queries.GetAsync(_client, "/api/tour/filters");
        using var json = JsonDocument.Parse(answer.Body);
        var data = json.RootElement.GetProperty("data");
        Assert.Equal(HttpStatusCode.OK, answer.Response.StatusCode);
        Assert.Equal(["destinations", "categories"], data.EnumerateObject().Select(x => x.Name));
        Assert.All(data.EnumerateObject().SelectMany(x => x.Value.EnumerateArray()),
            x => Assert.Equal(["id", "name"], x.EnumerateObject().Select(p => p.Name)));
        Assert.Equal([$"C{id}", $"Đ{id}", $"E{id}", $"Z{id}"], Names("destinations").Where(x => x.EndsWith(id)));
        Assert.Single(Names("categories"), _category.Name);
        Assert.DoesNotContain($"Unused{id}", answer.Body);

        // The number of queries stays the same and nothing is cached
        await fixture.ExecuteDbAsync(db => db.Categories.Where(x => x.Id == _category.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));
        await AddTourAsync("New", [$"New{id}"]);
        var later = await fixture.Queries.GetAsync(_client, "/api/tour/filters");
        Assert.Equal((2, 2), (answer.Queries.Count, later.Queries.Count));
        Assert.Contains($"New{id}", later.Body);
        Assert.DoesNotContain(_category.Name, later.Body);

        List<string> Names(string list) => data.GetProperty(list).EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToList();
    }

    [Fact]
    public async Task Category_is_a_filter_only_for_visible_tours()
    {
        var tour = await AddTourAsync("Only", []);
        Assert.Contains(_category.Name, await _client.GetStringAsync("/api/tour/filters"));

        await fixture.ExecuteDbAsync(db => db.Companies.Where(x => x.Id == _companyId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CompanyStatus.Pending)));
        Assert.DoesNotContain(_category.Name, await _client.GetStringAsync("/api/tour/filters"));

        await fixture.ExecuteDbAsync(async db =>
        {
            await db.Companies.Where(x => x.Id == _companyId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CompanyStatus.Approved));
            await db.Tours.Where(x => x.Id == tour.TourId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
        });
        Assert.DoesNotContain(_category.Name, await _client.GetStringAsync("/api/tour/filters"));
    }

    [Fact]
    public async Task Other_tour_routes_still_work()
    {
        var tour = await AddTourAsync("Routes", [], new Departure(Today.AddDays(5), Adult(1)));

        using var list = await _client.GetAsync($"/api/tour?$filter=id eq {tour.TourId}");
        var item = Assert.Single((await list.ReadJsonAsync()).EnumerateArray());
        Assert.Equal("Routes", item.GetProperty("title").GetString());
        Assert.True(item.TryGetProperty("tourScheduleResponses", out _));

        using var detail = await _client.GetAsync($"/api/tour/{tour.TourId}");
        Assert.Equal("Routes", (await detail.ReadJsonAsync()).GetProperty("tour").GetProperty("title").GetString());
        using var unknown = await _client.GetAsync($"/api/tour/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    private static TicketSpec Adult(decimal price) => new(TicketKind.Adult, price);

    private static TicketSpec Child(decimal price) => new(TicketKind.Child, price);

    private static string Dates(DateTime? from, DateTime? to) => $"fromDate={from:yyyy-MM-dd}&toDate={to:yyyy-MM-dd}";

    private async Task<Page> SearchAsync(string query)
    {
        using var response = await _client.GetAsync($"/api/tour/search?categoryIds={_category.Id}&{query}");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{query}: {body}");
        var data = (await response.ReadJsonAsync()).GetProperty("data");
        return new Page(data.GetProperty("items").EnumerateArray().ToList(), data.GetProperty("page").GetInt32(),
            data.GetProperty("pageSize").GetInt32(), data.GetProperty("totalCount").GetInt32(), data.GetProperty("totalPages").GetInt32());
    }

    private async Task AssertFoundAsync(string query, params string[] titles)
    {
        var page = await SearchAsync(query);

        Assert.True(titles.Order().SequenceEqual(page.Titles.Order()), $"{query}: found {string.Join(", ", page.Titles)}");
        Assert.Equal(titles.Length, page.TotalCount);
    }

    private Task<TestTour> AddTourAsync(string title, string[] destinations, params Departure[] departures) =>
        AddTourAsync(title, _companyId, destinations, departures);

    /// <summary>The result names the first departure and its first ticket.</summary>
    private async Task<TestTour> AddTourAsync(string title, Guid companyId, string[] destinations, params Departure[] departures)
    {
        var tour = new Tour(title, companyId, _category.Id, null, "CODE", null, null, null);
        var places = destinations.Distinct()
            .ToDictionary(x => x, x => new Destination { Id = Guid.NewGuid(), Name = x, Latitude = "1", Longitude = "1" });
        for (var i = 0; i < destinations.Length; i++)
            tour.TourDestinations.Add(new TourDestination(tour.Id, places[destinations[i]].Id, TimeSpan.Zero, TimeSpan.Zero, i, 0));

        foreach (var departure in departures)
        {
            var schedule = new TourSchedule(tour.Id, Today, Today);
            foreach (var ticket in departure.Tickets)
            {
                var type = tour.Tickets.SingleOrDefault(x => x.TicketKind == ticket.Kind);
                if (type is null) tour.Tickets.Add(type = new TicketType(ticket.Price, ticket.Minimum, ticket.Kind, tour.Id));
                schedule.AddTicket(new TourScheduleTicket(ticket.Price, ticket.Capacity, type.Id, schedule.Id));
            }

            tour.TourSchedules.Add(schedule);
        }

        await fixture.ExecuteDbAsync(async db =>
        {
            db.Destinations.AddRange(places.Values);
            db.Tours.Add(tour);
            foreach (var (schedule, departure) in tour.TourSchedules.Zip(departures))
            {
                db.Entry(schedule).Property(x => x.OpenDate).CurrentValue = departure.Day;
                db.Entry(schedule).Property(x => x.CloseDate).CurrentValue = departure.Day;
            }

            await db.SaveChangesAsync();
        });
        return new TestTour(tour.Id, tour.TourSchedules.FirstOrDefault()?.Id ?? Guid.Empty, tour.Tickets.FirstOrDefault()?.Id ?? Guid.Empty, companyId);
    }

    private async Task RateAsync(TestTour tour, params int[] stars)
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        foreach (var star in stars)
        {
            var bookingId = await fixture.CreateBookingAsync(user.Id, tour, BookingStatus.Completed);
            await fixture.ExecuteDbAsync(async db =>
            {
                db.Ratings.Add(new Rating(tour.TourId, user.Id, star, "Nice", bookingId));
                await db.SaveChangesAsync();
            });
        }
    }
}
