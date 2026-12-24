using System.Net;
using Api.IntegrationTests.Infrastructure;
using Application.Contracts.Job;
using Domain.Constants;
using Domain.Enum;
using Hangfire;
using Hangfire.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class SettlementTests(ApiFixture fixture)
{
    [Fact]
    public async Task Finished_bookings_are_settled_once()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var owner = await fixture.CreateUserAsync(ApplicationRole.OPERATOR, companyId);
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(companyId);
        var money = await MoneySnapshot.TakeAsync(fixture);
        var first = await fixture.CreatePaidOrderAsync(client, tour);
        var second = await fixture.CreatePaidOrderAsync(client, tour, 2);

        await FinishAsync(tour, daysAgo: 5);
        await SettleAsync();
        await SettleAsync();

        // 300,000 minus the commission of 10%
        Assert.Equal(270_000, await fixture.GetBalanceAsync(owner.Id));
        Assert.Equal(BookingStatus.Completed, (await fixture.GetBookingAsync(first)).Status);
        Assert.Equal(BookingStatus.Completed, (await fixture.GetBookingAsync(second)).Status);
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Parallel_runs_settle_once()
    {
        var (owner, client, tour) = await CreateAsync();
        using var _ = client;
        var money = await MoneySnapshot.TakeAsync(fixture);
        var orderId = await fixture.CreatePaidOrderAsync(client, tour);
        await FinishAsync(tour, daysAgo: 4);

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SettleAsync()));

        Assert.Equal(90_000, await fixture.GetBalanceAsync(owner.Id));
        var settlement = await fixture.ExecuteDbAsync(db =>
            db.Settlements.AsNoTracking().SingleAsync(x => x.BookingId == orderId));
        Assert.Equal((90_000m, 10_000m, 10d), (settlement.Amount, settlement.CommissionAmount, settlement.CommissionRate));
        Assert.True(await fixture.ExecuteDbAsync(db =>
            db.Transactions.AnyAsync(x => x.TransactionCode == settlement.TransactionCode)));
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Booking_waits_until_four_days_after_the_end()
    {
        var (owner, client, tour) = await CreateAsync();
        using var _ = client;
        var orderId = await fixture.CreatePaidOrderAsync(client, tour);
        await FinishAsync(tour, daysAgo: 3);

        await SettleAsync();

        await AssertNotSettledAsync(owner, orderId);
    }

    [Fact]
    public async Task Rating_does_not_skip_the_settlement()
    {
        var (owner, client, tour) = await CreateAsync();
        using var _ = client;
        var orderId = await fixture.CreatePaidOrderAsync(client, tour);
        await FinishAsync(tour, daysAgo: 5);

        using var response = await client.SendJsonAsync("POST", "/api/tour/rating",
            new { tourId = tour.TourId, bookingId = orderId, star = 5, comment = "Good" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AssertNotSettledAsync(owner, orderId);

        await SettleAsync();
        Assert.Equal(90_000, await fixture.GetBalanceAsync(owner.Id));
    }

    [Fact]
    public async Task Without_enough_money_the_booking_waits_for_the_next_run()
    {
        var (owner, client, tour) = await CreateAsync();
        using var _ = client;
        var orderId = await fixture.CreatePaidOrderAsync(client, tour);
        await FinishAsync(tour, daysAgo: 5);

        await fixture.WithEmptyPoolAsync(SettleAsync);
        await AssertNotSettledAsync(owner, orderId);

        await SettleAsync();
        Assert.Equal(90_000, await fixture.GetBalanceAsync(owner.Id));
    }

    [Fact]
    public async Task Problem_with_one_booking_does_not_stop_the_others()
    {
        // The first company has nobody who can receive money, and the rate of the second makes no sense
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var withoutOperator = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var skipped = await fixture.CreatePaidOrderAsync(client, withoutOperator);
        var (badOwner, badClient, badTour) = await CreateAsync();
        using var _ = badClient;
        var failed = await fixture.CreatePaidOrderAsync(badClient, badTour);
        await fixture.ExecuteDbAsync(db => db.Companies.Where(x => x.Id == badTour.CompanyId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CommissionRate, 150)));
        var (owner, goodClient, tour) = await CreateAsync();
        using var __ = goodClient;
        await fixture.CreatePaidOrderAsync(goodClient, tour);
        foreach (var x in new[] { withoutOperator, badTour, tour }) await FinishAsync(x, daysAgo: 5);

        await SettleAsync();

        Assert.Equal(90_000, await fixture.GetBalanceAsync(owner.Id));
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(skipped)).Status);
        await AssertNotSettledAsync(badOwner, failed);
    }

    [Fact]
    public void Only_the_settlement_runs_every_night()
    {
        var storage = fixture.Factory.Services.GetRequiredService<JobStorage>();
        using (var connection = storage.GetConnection())
        {
            // As an earlier version left it
            connection.SetRangeInHash("recurring-job:HardDeleteJob", new Dictionary<string, string> { ["Cron"] = "0 0 1 * *" });
            using var transaction = connection.CreateWriteTransaction();
            transaction.AddToSet("recurring-jobs", "HardDeleteJob");
            transaction.Commit();
        }

        using var factory = new DtpWebApplicationFactory(fixture.Settings);
        _ = factory.Server;

        using var reader = storage.GetConnection();
        Assert.Equal(nameof(IOrderJobService.MarkToursAsCompleted), Assert.Single(reader.GetRecurringJobs()).Id);
    }

    private async Task<(TestUser Owner, HttpClient Client, TestTour Tour)> CreateAsync()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var owner = await fixture.CreateUserAsync(ApplicationRole.OPERATOR, companyId);
        var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        return (owner, client, await fixture.CreateTourAsync(companyId));
    }

    private async Task AssertNotSettledAsync(TestUser owner, Guid orderId)
    {
        Assert.Equal(0, await fixture.GetBalanceAsync(owner.Id));
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.False(await fixture.ExecuteDbAsync(db => db.Settlements.AnyAsync(x => x.BookingId == orderId)));
    }

    private Task FinishAsync(TestTour tour, int daysAgo) =>
        fixture.MoveScheduleAsync(tour, fixture.Clock.VietnamToday.AddDays(-daysAgo), fixture.Clock.VietnamToday.AddDays(-daysAgo));

    private async Task SettleAsync()
    {
        await using var scope = fixture.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IOrderJobService>().MarkToursAsCompleted();
    }
}
