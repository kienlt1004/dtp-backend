using System.Net;
using Api.IntegrationTests.Infrastructure;
using Application.Features.Order.Commands;
using Application.Features.Payment;
using Domain.Common;
using Domain.Constants;
using Domain.Enum;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

/// <summary>What customers can do with tours of a company that has no licence or was deleted.</summary>
[Collection(ApiCollection.Name)]
public class CompanyOrderTests(ApiFixture fixture)
{
    [Theory]
    [InlineData("unlicensed")]
    [InlineData("deleted")]
    public async Task Order_needs_a_licensed_company_that_is_not_deleted(string state)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        await client.PlaceOrderAsync(tour);
        await ChangeCompanyAsync(tour.CompanyId, state);
        var before = await fixture.GetDatabaseStateAsync();

        using var response = await client.SendJsonAsync("POST", "/api/order", TestData.OrderRequest(tour));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Tour is closed", (await response.ReadJsonAsync()).GetProperty("title").GetString());
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
    }

    /// <summary>The same through the API: a tour can be opened again after its company was deleted.</summary>
    [Fact]
    public async Task Reopened_tour_of_a_deleted_company_cannot_be_ordered()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        using var deleted = await admin.DeleteAsync($"/api/company/{tour.CompanyId}");
        using var opened = await admin.SendJsonAsync("PUT", $"/api/tour/closetour/{tour.TourId}", "remark");
        using var scheduled = await admin.SendJsonAsync("POST", $"/api/tour/addschedule/{tour.TourId}", new
        {
            tourId = tour.TourId, openDay = fixture.Clock.VietnamToday.AddDays(50), closeDay = fixture.Clock.VietnamToday.AddDays(50),
            scheduleFrequency = "Daily"
        });
        Assert.All(new[] { deleted, opened, scheduled }, x => Assert.True(x.IsSuccessStatusCode, x.ToString()));
        var scheduleId = await fixture.ExecuteDbAsync(db => db.TourSchedules
            .Where(x => x.TourId == tour.TourId && !x.IsDeleted).Select(x => x.Id).SingleAsync());

        using var response = await client.SendJsonAsync("POST", "/api/order",
            TestData.OrderRequest(tour with { ScheduleId = scheduleId }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Tour is closed", await response.Content.ReadAsStringAsync());

        // It must not break the list for everyone either
        using var visitor = fixture.CreateClient();
        using var list = await visitor.GetAsync("/api/tour");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.DoesNotContain(tour.TourId.ToString(), await list.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("unlicensed")]
    [InlineData("deleted")]
    public async Task Unpaid_order_cannot_be_paid_any_more_and_expires(string state)
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        await fixture.FundAsync(user.Id, 500_000);
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var orderId = await client.PlaceOrderAsync(tour);
        await ChangeCompanyAsync(tour.CompanyId, state);

        using var payOs = await client.CheckoutAsync(orderId);
        Assert.Equal(HttpStatusCode.Conflict, payOs.StatusCode);
        await using (var scope = fixture.CreateScope())
        {
            await Assert.ThrowsAsync<ConflictException>(() =>
                scope.ServiceProvider.GetRequiredService<WalletPayment>().PayAsync(orderId, default));
        }

        Assert.Equal(BookingStatus.Submitted, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Null(await fixture.GetPaymentAsync(orderId));
        Assert.Equal(500_000, await fixture.GetBalanceAsync(user.Id));

        await using (var scope = fixture.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<BookingCancellation>().ExpireAsync(orderId, default);
        }

        Assert.Equal(BookingStatus.Cancelled, (await fixture.GetBookingAsync(orderId)).Status);
    }

    [Theory]
    [InlineData("unlicensed")]
    [InlineData("deleted")]
    public async Task Paid_orders_are_still_refunded_and_settled(string state)
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var companyId = await fixture.CreateCompanyAsync();
        var owner = await fixture.CreateUserAsync(ApplicationRole.OPERATOR, companyId);
        var tour = await fixture.CreateTourAsync(companyId);
        var money = await MoneySnapshot.TakeAsync(fixture);
        var (refunded, settled) = (await fixture.CreatePaidOrderAsync(client, tour), await client.PlaceOrderAsync(tour));
        await fixture.AddPendingPaymentAsync(settled);
        await ChangeCompanyAsync(companyId, state);

        // The customer was already on the page of PayOS
        await fixture.PayAsync(settled);
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(settled)).Status);

        using var cancelled = await client.SendJsonAsync("PUT", $"/api/order/{refunded}", "remark");
        Assert.True(cancelled.IsSuccessStatusCode, await cancelled.Content.ReadAsStringAsync());
        Assert.Equal(100_000, await fixture.GetBalanceAsync(user.Id));

        var day = fixture.Clock.VietnamToday.AddDays(-5);
        await fixture.MoveScheduleAsync(tour, day, day);
        await using (var scope = fixture.CreateScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new SettleBooking(settled)));
        }

        Assert.Equal(90_000, await fixture.GetBalanceAsync(owner.Id));
        await money.AssertBalancedAsync(fixture);
    }

    [Theory]
    [InlineData("unlicensed")]
    [InlineData("deleted")]
    [InlineData("deleted with its tours")]
    public async Task Basket_shows_that_the_tour_is_not_available(string state)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var other = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        using var added = await client.SendJsonAsync("POST", "/api/basket", new
        {
            items = new[] { tour, other }.Select(x => new { tourScheduleId = x.ScheduleId, ticketTypeId = x.TicketTypeId, quantity = 1 })
        });
        Assert.Equal(HttpStatusCode.NoContent, added.StatusCode);
        Assert.Equal([true, true], (await GetAsync()).Values);

        if (state == "deleted with its tours")
        {
            using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
            using var deleted = await admin.DeleteAsync($"/api/company/{tour.CompanyId}");
            Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        }
        else
        {
            await ChangeCompanyAsync(tour.CompanyId, state);
        }

        var items = await GetAsync();
        Assert.True(items[other.ScheduleId]);
        if (state == "deleted with its tours") Assert.DoesNotContain(tour.ScheduleId, items.Keys);
        else Assert.False(items[tour.ScheduleId]);

        async Task<Dictionary<Guid, bool>> GetAsync()
        {
            using var response = await client.GetAsync("/api/basket");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.ReadJsonAsync()).EnumerateArray().ToDictionary(
                x => x.GetProperty("tourScheduleId").GetGuid(), x => x.GetProperty("isTourScheduleAvailable").GetBoolean());
        }
    }

    /// <summary>Directly, because deleting a company through the API also closes its tours.</summary>
    private Task ChangeCompanyAsync(Guid companyId, string state) => fixture.ExecuteDbAsync(db =>
    {
        var company = db.Companies.Where(x => x.Id == companyId);
        return state == "deleted"
            ? company.ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true))
            : company.ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CompanyStatus.Pending));
    });
}
