using System.Net;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class RefundTests(ApiFixture fixture)
{
    [Theory]
    [InlineData("closetour")]
    [InlineData("tourschedule")]
    [InlineData("company")]
    public async Task Cancellation_by_the_company_refunds_everything(string route)
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        // Tomorrow, so a customer would get nothing back
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync(), startsInDays: 1);
        var money = await MoneySnapshot.TakeAsync(fixture);
        var paid = new[] { await fixture.CreatePaidOrderAsync(client, tour), await fixture.CreatePaidOrderAsync(client, tour, 2) };
        var waiting = await client.PlaceOrderAsync(tour);
        await fixture.AddPendingPaymentAsync(waiting);
        var submitted = await client.PlaceOrderAsync(tour);

        using var response = await (route switch
        {
            "closetour" => admin.SendJsonAsync("PUT", $"/api/tour/closetour/{tour.TourId}", "remark"),
            "tourschedule" => admin.SendJsonAsync("DELETE", $"/api/tour/tourschedule/{tour.TourId}", new
            {
                startDay = fixture.Clock.VietnamToday.ToString("yyyy-MM-dd"),
                endDay = fixture.Clock.VietnamToday.AddDays(5).ToString("yyyy-MM-dd"),
                remark = "remark"
            }),
            _ => admin.DeleteAsync($"/api/company/{tour.CompanyId}")
        });

        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.Equal(300_000, await fixture.GetBalanceAsync(user.Id));
        foreach (var id in paid) Assert.Equal(PaymentStatus.Refunded, (await fixture.GetPaymentAsync(id))!.Status);
        Assert.Equal(PaymentStatus.Canceled, (await fixture.GetPaymentAsync(waiting))!.Status);
        foreach (var id in paid.Append(waiting).Append(submitted))
        {
            Assert.Equal(BookingStatus.Cancelled, (await fixture.GetBookingAsync(id)).Status);
        }

        await money.AssertBalancedAsync(fixture);
    }

    /// <summary>Free on the first day after booking, 30% fee after that, nothing back in the last 3 days.</summary>
    [Theory]
    [InlineData(0, 30, 100_000)]
    [InlineData(2, 30, 70_000)]
    [InlineData(2, 4, 70_000)]
    [InlineData(2, 3, 0)]
    [InlineData(0, 2, 0)]
    public async Task Customer_gets_what_the_policy_says(int bookedDaysAgo, int startsInDays, int refund)
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync(), startsInDays);
        var money = await MoneySnapshot.TakeAsync(fixture);
        var orderId = await fixture.CreatePaidOrderAsync(client, tour);
        await fixture.ExecuteDbAsync(db => db.TourBookings.Where(x => x.Id == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, DateTime.UtcNow.AddDays(-bookedDaysAgo))));

        Assert.Equal(HttpStatusCode.NoContent, await CancelAsync(client, orderId));
        Assert.Equal(HttpStatusCode.Conflict, await CancelAsync(client, orderId));

        Assert.Equal(refund, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(BookingStatus.Cancelled, (await fixture.GetBookingAsync(orderId)).Status);
        // The money that was kept has to stay visible
        Assert.Equal(refund > 0 ? PaymentStatus.Refunded : PaymentStatus.Completed,
            (await fixture.GetPaymentAsync(orderId))!.Status);
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Parallel_cancellations_refund_once()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var money = await MoneySnapshot.TakeAsync(fixture);
        var orderId = await fixture.CreatePaidOrderAsync(client, tour);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => CancelAsync(client, orderId)));

        Assert.Single(results, HttpStatusCode.NoContent);
        Assert.Equal(100_000, await fixture.GetBalanceAsync(user.Id));
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Nothing_is_cancelled_when_the_platform_cannot_pay_the_refund()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var orderId = await fixture.CreatePaidOrderAsync(client, tour);

        await fixture.WithEmptyPoolAsync(async () =>
            Assert.Equal(HttpStatusCode.Conflict, await CancelAsync(client, orderId)));

        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Equal(PaymentStatus.Completed, (await fixture.GetPaymentAsync(orderId))!.Status);
        Assert.Equal(0, await fixture.GetBalanceAsync(user.Id));
    }

    [Fact]
    public async Task Started_tour_keeps_its_paid_bookings_when_it_is_closed()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var paid = await fixture.CreatePaidOrderAsync(client, tour);
        var open = await client.PlaceOrderAsync(tour);
        await fixture.MoveScheduleAsync(tour, fixture.Clock.VietnamToday.AddDays(-1), fixture.Clock.VietnamToday.AddDays(1));

        using var response = await admin.SendJsonAsync("PUT", $"/api/tour/closetour/{tour.TourId}", "remark");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(paid)).Status);
        Assert.Equal(BookingStatus.Cancelled, (await fixture.GetBookingAsync(open)).Status);
        Assert.Equal(0, await fixture.GetBalanceAsync(user.Id));
    }

    private static async Task<HttpStatusCode> CancelAsync(HttpClient client, Guid orderId)
    {
        using var response = await client.SendJsonAsync("PUT", $"/api/order/{orderId}", "remark");
        return response.StatusCode;
    }
}
