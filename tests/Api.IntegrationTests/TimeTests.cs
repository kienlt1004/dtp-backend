using System.Net;
using System.Reflection;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Application.Contracts.Job;
using Application.Messaging.Wallet;
using Domain.Constants;
using Hangfire;
using Hangfire.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

/// <summary>
/// Rules follow the clock in Vietnam, technical times are stored in UTC, and the time zone of the server does not matter.
/// The dates are in the past, so that settling these bookings does not touch those of other tests.
/// </summary>
[Collection(ApiCollection.Name)]
public class TimeTests(ApiFixture fixture)
{
    private static readonly DateTime Day = new(2024, 5, 20);

    [Fact]
    public async Task Tour_starts_at_midnight_in_vietnam()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await CreateTourAsync(Day);

        using (fixture.Clock.StopAt(Day.AddSeconds(-1))) Assert.Equal(HttpStatusCode.Created, await OrderAsync(client, tour));
        using (fixture.Clock.StopAt(Day.AddSeconds(1))) Assert.Equal(HttpStatusCode.Conflict, await OrderAsync(client, tour));
    }

    [Theory]
    [InlineData(-1, 100_000)]
    [InlineData(0, 70_000)]
    public async Task Cancellation_is_free_for_one_day(int seconds, int refund)
    {
        // Booked late in the evening, so the day changes twice in Vietnam and at another moment in UTC
        var bookedAt = Day.AddDays(-20).AddHours(23.5);

        Assert.Equal(refund, await BookAndCancelAsync(bookedAt, bookedAt.AddDays(1).AddSeconds(seconds)));
    }

    [Theory]
    [InlineData(-1, 70_000)]
    [InlineData(0, 0)]
    public async Task Nothing_is_refunded_from_the_third_day_before_the_tour(int seconds, int refund) =>
        Assert.Equal(refund, await BookAndCancelAsync(Day.AddDays(-20), Day.AddDays(-3).AddSeconds(seconds)));

    [Fact]
    public async Task Booking_is_settled_from_the_fourth_day_after_the_tour()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var owner = await fixture.CreateUserAsync(ApplicationRole.OPERATOR, companyId);
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await CreateTourAsync(Day, companyId);
        using (fixture.Clock.StopAt(Day.AddDays(-10))) await fixture.CreatePaidOrderAsync(client, tour);

        using (fixture.Clock.StopAt(Day.AddDays(4).AddSeconds(-1))) await SettleAsync();
        Assert.Equal(0, await fixture.GetBalanceAsync(owner.Id));

        using (fixture.Clock.StopAt(Day.AddDays(4))) await SettleAsync();
        Assert.Equal(90_000, await fixture.GetBalanceAsync(owner.Id));
    }

    [Theory]
    [InlineData(ApplicationRole.OPERATOR, "operator")]
    [InlineData(ApplicationRole.ADMIN, "admin")]
    public async Task Income_report_covers_the_whole_month_in_vietnam(string role, string report)
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var reader = (await fixture.CreateLoggedInUserAsync(role, companyId)).Client;
        // The admin sees the bookings of all tests, so every case has a month of its own
        var month = new DateTime(role == ApplicationRole.ADMIN ? 2023 : 2022, 3, 1);
        var next = month.AddMonths(1);
        var tour = await CreateTourAsync(next.AddDays(40), companyId);
        foreach (var moment in new[] { month.AddSeconds(-1), month, next.AddSeconds(-1), next })
        {
            using (fixture.Clock.StopAt(moment)) await fixture.CreatePaidOrderAsync(client, tour);
        }

        Assert.Equal(["03-01", "03-31"], await GetDaysAsync(next.AddMinutes(-1)));
        Assert.Equal(["04-01"], await GetDaysAsync(next.AddMinutes(1)));

        async Task<List<string>> GetDaysAsync(DateTime moment)
        {
            using var _ = fixture.Clock.StopAt(moment);
            using var response = await reader.GetAsync($"/api/tour/{report}/analys");
            return (await response.ReadJsonAsync()).GetProperty("data").GetProperty("dailySales").EnumerateArray()
                .Select(x => x.GetProperty("date").GetString()![5..]).ToList();
        }
    }

    [Fact]
    public async Task Voucher_expires_by_the_clock_in_vietnam()
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await CreateTourAsync(Day.AddDays(30));
        var expiry = Day.AddHours(5);

        using (fixture.Clock.StopAt(expiry.AddMinutes(1)))
        {
            using var late = await CreateAsync("2024-05-20T05:00:00");
            Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
        }

        string code;
        using (fixture.Clock.StopAt(expiry.AddMinutes(-1)))
        {
            // The same moment, once without and once with an offset
            using var created = await CreateAsync("2024-05-20T05:00:00");
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            using var withOffset = await CreateAsync("2024-05-19T22:00:00Z");
            var ids = new[] { await ReadIdAsync(created), await ReadIdAsync(withOffset) };
            var vouchers = await fixture.ExecuteDbAsync(db => db.Voucher.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync());
            Assert.Equal([expiry, expiry], vouchers.Select(x => x.ExpiryDate));
            code = vouchers[0].Code;
        }

        using (fixture.Clock.StopAt(expiry)) Assert.Equal(HttpStatusCode.Created, await OrderAsync(client, tour, code));
        using (fixture.Clock.StopAt(expiry.AddSeconds(1))) Assert.Equal(HttpStatusCode.BadRequest, await OrderAsync(client, tour, code));

        Task<HttpResponseMessage> CreateAsync(string expiryDate) => admin.SendJsonAsync("POST", "/api/voucher",
            new { maxDiscountAmount = 1000, percent = 0.1, expiryDate, quantity = 5, description = "x" });
    }

    [Fact]
    public async Task Tickets_are_listed_from_tomorrow_in_vietnam()
    {
        using var client = fixture.CreateClient();
        var tour = await CreateTourAsync(Day);

        Assert.Equal(1, await CountAsync(Day.AddSeconds(-1)));
        Assert.Equal(0, await CountAsync(Day));

        async Task<int> CountAsync(DateTime moment)
        {
            using var _ = fixture.Clock.StopAt(moment);
            using var response = await client.GetAsync($"/api/tour/scheduleticket/{tour.TourId}");
            return (await response.ReadJsonAsync()).GetProperty("data").GetArrayLength();
        }
    }

    [Fact]
    public async Task Times_are_stored_in_utc_and_sent_as_vietnam_time()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        using var staff = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        var tour = await CreateTourAsync(Day.AddDays(30), companyId);
        Guid orderId;
        // 18:30 UTC on the day before
        using (fixture.Clock.StopAt(Day.AddHours(1.5)))
        {
            orderId = await fixture.CreatePaidOrderAsync(client, tour);
            await fixture.FundAsync(user.Id, 1_000);
        }

        var stored = await fixture.ExecuteDbAsync(db => db.Database.SqlQuery<string>(
            $"SELECT DATE_FORMAT(`CreatedAt`, '%Y-%m-%d %H:%i') AS `Value` FROM `TourBookings` WHERE `Id` = {orderId}").SingleAsync());
        var booking = await fixture.GetBookingAsync(orderId);
        Assert.Equal("2024-05-19 18:30", stored);
        Assert.Equal((DateTimeKind.Utc, Day.AddHours(-5.5)), (booking.CreatedAt.Kind, booking.CreatedAt));
        Assert.Equal(DateTimeKind.Unspecified, (await fixture.ExecuteDbAsync(db =>
            db.TourSchedules.AsNoTracking().SingleAsync(x => x.Id == tour.ScheduleId))).OpenDate!.Value.Kind);

        using var details = await client.GetAsync($"/api/order/{orderId}");
        var order = await details.ReadJsonAsync();
        Assert.Equal("2024-05-20T01:30:00", order.GetProperty("orderDate").GetString());
        Assert.Equal("2024-06-19T00:00:00", order.GetProperty("tourDate").GetString());

        // Filters see the same day as the client
        foreach (var (reader, url, property) in new[]
                 {
                     (staff, $"/api/order/tour/{tour.TourId}?", "orderDate"),
                     (client, "/api/wallet/transaction?", "createdAt")
                 })
        {
            var times = await GetTimesAsync(reader, $"{url}$filter={property} eq 2024-05-20&$orderby={property}", property);
            Assert.NotEmpty(times);
            Assert.All(times, x => Assert.Equal("2024-05-20T01:30:00", x));
            Assert.Empty(await GetTimesAsync(reader, $"{url}$filter={property} eq 2024-05-19", property));
        }

        var message = fixture.Factory.PublishedMessages.OfType<TransactionRecordedIntegrationEvent>()
            .Last(x => x.Email == user.Email);
        Assert.Equal((DateTimeKind.Unspecified, Day.AddHours(1.5)), (message.CreatedDate.Kind, message.CreatedDate));
    }

    [Fact]
    public async Task Full_timestamps_can_be_filtered_with_an_offset()
    {
        using var client = fixture.CreateClient();
        TestTour tour;
        using (fixture.Clock.StopAt(Day.AddHours(1.5))) tour = await CreateTourAsync(Day);

        var filter = $"/api/tour?$filter=id eq {tour.TourId} and createdAt";
        Assert.Equal(["2024-05-20T01:30:00"], await GetTimesAsync(client, $"{filter} ge 2024-05-19T18:30:00Z", "createdAt"));
        Assert.Single(await GetTimesAsync(client, $"{filter} eq 2024-05-20T01:30:00%2B07:00", "createdAt"));
        Assert.Empty(await GetTimesAsync(client, $"{filter} gt 2024-05-19T18:30:00Z", "createdAt"));
    }

    [Theory]
    [InlineData(-11)]
    [InlineData(0)]
    [InlineData(14)]
    public async Task Time_zone_of_the_server_changes_nothing(int offset)
    {
        var bookedAt = Day.AddDays(-20).AddHours(1);
        using var zone = ServerTimeZone.Use(TimeSpan.FromHours(offset));
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var tour = await CreateTourAsync(Day);
        using var _ = fixture.Clock.StopAt(bookedAt);
        var orderId = await client.PlaceOrderAsync(tour);

        using var checkout = await client.CheckoutAsync(orderId);

        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        var refCode = (await fixture.GetBookingAsync(orderId)).RefCode;
        Assert.Equal(new DateTimeOffset(bookedAt.AddHours(1), TimeSpan.FromHours(7)),
            fixture.Payments.CreatedLinks.Single(x => x.OrderCode == refCode).ExpiresAt);
        using var details = await client.GetAsync($"/api/order/{orderId}");
        Assert.Equal("2024-04-30T01:00:00", (await details.ReadJsonAsync()).GetProperty("orderDate").GetString());

        // Midnight in Vietnam, as a browser there sends it
        using var added = await admin.SendJsonAsync("POST", $"/api/tour/addschedule/{tour.TourId}",
            new { openDay = "2024-07-31T17:00:00Z", closeDay = "2024-08-01T00:00:00+07:00", scheduleFrequency = "daily" });
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Equal(new DateTime(2024, 8, 1), await fixture.ExecuteDbAsync(db => db.TourSchedules
            .Where(x => x.TourId == tour.TourId && x.Id != tour.ScheduleId).Select(x => x.OpenDate).SingleAsync()));

        Assert.Equal(70_000, await BookAndCancelAsync(bookedAt, Day.AddDays(-3).AddSeconds(-1)));
        Assert.Equal(0, await BookAndCancelAsync(bookedAt, Day.AddDays(-3)));
    }

    [Fact]
    public void Settlement_runs_at_two_in_the_night_in_vietnam()
    {
        using var connection = fixture.Factory.Services.GetRequiredService<JobStorage>().GetConnection();

        var job = connection.GetRecurringJobs().Single(x => x.Id == nameof(IOrderJobService.MarkToursAsCompleted));

        Assert.Equal(new TimeSpan(19, 0, 0), job.NextExecution!.Value.TimeOfDay);
    }

    [Fact]
    public async Task Unreadable_time_is_a_bad_request()
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;

        foreach (object expiryDate in new object[] { "tomorrow", 5 })
        {
            using var response = await admin.SendJsonAsync("POST", "/api/voucher",
                new { maxDiscountAmount = 1000, percent = 0.1, expiryDate, quantity = 5, description = "x" });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    /// <summary>Returns what the customer got back.</summary>
    private async Task<decimal> BookAndCancelAsync(DateTime bookedAt, DateTime cancelledAt)
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var tour = await CreateTourAsync(Day);
        Guid orderId;
        using (fixture.Clock.StopAt(bookedAt)) orderId = await fixture.CreatePaidOrderAsync(client, tour);

        using (fixture.Clock.StopAt(cancelledAt))
        {
            using var response = await client.SendJsonAsync("PUT", $"/api/order/{orderId}", "remark");
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        return await fixture.GetBalanceAsync(user.Id);
    }

    /// <summary>The one day of the tour does not depend on the real date.</summary>
    private async Task<TestTour> CreateTourAsync(DateTime day, Guid? companyId = null)
    {
        var tour = await fixture.CreateTourAsync(companyId ?? await fixture.CreateCompanyAsync());
        await fixture.MoveScheduleAsync(tour, day, day);
        return tour;
    }

    private async Task SettleAsync()
    {
        await using var scope = fixture.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IOrderJobService>().MarkToursAsCompleted();
    }

    private static async Task<HttpStatusCode> OrderAsync(HttpClient client, TestTour tour, string? voucherCode = null)
    {
        using var response = await client.SendJsonAsync("POST", "/api/order", TestData.OrderRequest(tour, 1, voucherCode));
        return response.StatusCode;
    }

    private static async Task<Guid> ReadIdAsync(HttpResponseMessage response) =>
        (await response.ReadJsonAsync()).GetProperty("id").GetGuid();

    private static async Task<List<string?>> GetTimesAsync(HttpClient client, string url, string property)
    {
        using var response = await client.GetAsync(url);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var json = await response.ReadJsonAsync();
        var items = json.ValueKind == JsonValueKind.Array ? json : json.GetProperty("value");
        return items.EnumerateArray().Select(x => x.GetProperty(property).GetString()).ToList();
    }

    /// <summary>Changes <see cref="TimeZoneInfo.Local"/>, which .NET has no public way for.</summary>
    private sealed class ServerTimeZone : IDisposable
    {
        public static ServerTimeZone Use(TimeSpan offset)
        {
            _ = TimeZoneInfo.Local;
            var cache = typeof(TimeZoneInfo).GetField("s_cachedData", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
            cache.GetType().GetField("_localTimeZone", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(cache, TimeZoneInfo.CreateCustomTimeZone("Server", offset, "Server", "Server"));
            Assert.Equal(offset, TimeZoneInfo.Local.BaseUtcOffset);
            Assert.Equal(offset, DateTimeOffset.Now.Offset);
            return new ServerTimeZone();
        }

        public void Dispose() => TimeZoneInfo.ClearCachedData();
    }
}
