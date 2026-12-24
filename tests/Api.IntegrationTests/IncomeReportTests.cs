using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Domain.Entities;
using Domain.Enum;
using Domain.ValueObject;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

/// <summary>The database adds up the reports, so they are compared with the rules of the domain here.</summary>
[Collection(ApiCollection.Name)]
public class IncomeReportTests(ApiFixture fixture)
{
    [Theory]
    [InlineData(ApplicationRole.OPERATOR, "operator", 2019)]
    [InlineData(ApplicationRole.ADMIN, "admin", 2018)] // sees the bookings of all tests, so it needs a month without any
    public async Task Report_adds_up_what_the_domain_calculates(string role, string report, int year)
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var reader = (await fixture.CreateLoggedInUserAsync(role, companyId)).Client;
        var customer = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var tours = new List<TestTour>();
        foreach (var price in new[] { 33_333.33m, 0.01m, 99_999.99m }) tours.Add(await fixture.CreateTourAsync(companyId, price: price));
        var foreignTour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        // Before and after midnight in Vietnam, which is the same day in UTC
        var evening = new DateTime(year, 5, 10, 23, 59, 59);
        var night = evening.AddSeconds(1);

        List<TourBooking> sold =
        [
            await BookAsync(tours[0], evening, BookingStatus.Paid, 3, percent: 0.07),
            await BookAsync(tours[1], evening, BookingStatus.Completed, 7),
            await BookAsync(tours[2], night, BookingStatus.Paid, 1, percent: 0.333),
            await BookAsync(tours[0], night, BookingStatus.Completed, 2)
        ];
        await BookAsync(tours[2], night, BookingStatus.Cancelled, 50);
        await BookAsync(tours[2], night, BookingStatus.Submitted, 50);
        await BookAsync(tours[2], night, BookingStatus.AwaitingPayment, 50);
        var foreign = await BookAsync(foreignTour, night, BookingStatus.Paid, 4);
        if (role == ApplicationRole.ADMIN) sold.Add(foreign);

        var data = await GetReportAsync(new DateTime(year, 5, 20));

        var expected = sold.GroupBy(x => x.CreatedAt.AddHours(7).Date).OrderBy(x => x.Key)
            .Select(x => (x.Key.ToString("yyyy-MM-dd"), x.Sum(b => b.Tickets.Sum(t => t.Quantity)), x.Sum(b => b.NetCost())));
        Assert.Equal(expected, data.GetProperty("dailySales").EnumerateArray().Select(x =>
            (x.GetProperty("date").GetString()!, x.GetProperty("ticketsSold").GetInt32(), x.GetProperty("totalIncome").GetDecimal())));
        Assert.True(sold[0].DiscountAmount > 0);

        if (role == ApplicationRole.ADMIN) return;

        Assert.Equal([(tours[1].TourId, 7), (tours[0].TourId, 5), (tours[2].TourId, 1)],
            data.GetProperty("topTours").EnumerateArray().Select(x =>
                (x.GetProperty("tourId").GetGuid(), x.GetProperty("ticketsSold").GetInt32())));

        async Task<TourBooking> BookAsync(TestTour tour, DateTime moment, BookingStatus status, int quantity, double percent = 0)
        {
            using var _ = fixture.Clock.StopAt(moment);
            var now = fixture.Clock.GetUtcNow();
            var id = await fixture.ExecuteDbAsync(async db =>
            {
                var schedule = await db.TourSchedules.Include(x => x.TourScheduleTickets).ThenInclude(x => x.TicketType)
                    .SingleAsync(x => x.Id == tour.ScheduleId);
                var booking = new TourBooking(customer.Id, tour.ScheduleId, schedule, "Guest", "0912345678", "guest@example.test");
                booking.AddTicket(quantity, tour.TicketTypeId, now);
                if (percent > 0)
                {
                    var voucher = new Voucher(1_000_000, percent, moment.AddDays(1), 1, "", now);
                    db.Voucher.Add(voucher);
                    booking.ApplyVoucher(voucher, now);
                }

                db.TourBookings.Add(booking);
                db.Entry(booking).Property(x => x.Status).CurrentValue = status;
                await db.SaveChangesAsync();
                return booking.Id;
            });
            return await fixture.GetBookingAsync(id);
        }

        async Task<JsonElement> GetReportAsync(DateTime moment)
        {
            using var _ = fixture.Clock.StopAt(moment);
            using var response = await reader.GetAsync($"/api/tour/{report}/analys");
            return (await response.ReadJsonAsync()).GetProperty("data");
        }
    }

    [Fact]
    public async Task Top_tours_of_the_admin_count_only_paid_bookings()
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var companyId = await fixture.CreateCompanyAsync();
        var open = await fixture.CreateTourAsync(companyId, capacity: 100_000, price: 1);
        var paid = await fixture.CreateTourAsync(companyId, capacity: 100_000, price: 1);
        await client.PlaceOrderAsync(open, 60_000);
        await fixture.CreatePaidOrderAsync(client, paid, 50_000);

        using var response = await admin.GetAsync("/api/tour/admin/analys");
        var top = (await response.ReadJsonAsync()).GetProperty("data").GetProperty("topTours").EnumerateArray()
            .Select(x => x.GetProperty("tourId").GetGuid()).ToList();

        Assert.Equal(paid.TourId, top[0]);
        Assert.DoesNotContain(open.TourId, top);
    }

    [Fact]
    public async Task Newest_bookings_show_what_they_cost()
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var owner = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(companyId);
        var orderId = await client.PlaceOrderAsync(tour, 3);

        using var response = await owner.GetAsync("/api/tour/operator/analys");
        var newest = Assert.Single((await response.ReadJsonAsync()).GetProperty("data").GetProperty("newestBookings").EnumerateArray());

        Assert.Equal((await fixture.GetBookingAsync(orderId)).NetCost(), newest.GetProperty("totalCost").GetDecimal());
        Assert.Equal(300_000, newest.GetProperty("totalCost").GetDecimal());
    }
}
