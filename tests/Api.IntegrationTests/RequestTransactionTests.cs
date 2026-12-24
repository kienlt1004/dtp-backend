using System.Net;
using Api.IntegrationTests.Infrastructure;
using Application.Contracts.Job;
using Application.Contracts.Persistence;
using Domain.Constants;
using Infrastructure.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class RequestTransactionTests(ApiFixture fixture)
{
    [Fact]
    public async Task Failure_at_the_end_of_a_request_rolls_everything_back()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        await client.SendJsonAsync("POST", "/api/basket", new
        {
            items = new[] { new { tourScheduleId = tour.ScheduleId, ticketTypeId = tour.TicketTypeId, quantity = 1 } }
        });

        // Scheduling the expiry job is the last step of placing an order
        await using var factory = new DtpWebApplicationFactory(fixture.Settings, services =>
        {
            services.RemoveAll<IOrderJobService>();
            services.AddScoped<IOrderJobService, FailingOrderJobService>();
        });
        using var failing = factory.CreateClient();
        failing.BaseAddress = new Uri("https://localhost");
        failing.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        using var response = await failing.SendJsonAsync("POST", "/api/order", TestData.OrderRequest(tour));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.False(await fixture.ExecuteDbAsync(db => db.TourBookings.AnyAsync(x => x.UserId == user.Id)));
        Assert.Equal(1, await fixture.ExecuteDbAsync(db =>
            db.Baskets.Where(x => x.UserId == user.Id).SelectMany(x => x.Items).CountAsync()));
    }

    [Fact]
    public async Task Lock_replaces_values_that_were_read_before()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        await using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DtpDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var wallet = await db.Wallets.SingleAsync(x => x.UserId == user.Id);
        await fixture.FundAsync(user.Id, 100_000);
        Assert.Equal(0, wallet.Balance);

        await unitOfWork.ExecuteAsync(async () =>
        {
            var locked = (await unitOfWork.LockWalletsAsync([wallet.Id]))[wallet.Id];
            Assert.Same(wallet, locked);
            Assert.Equal(100_000, locked.Balance);
            Assert.Equal(EntityState.Unchanged, db.Entry(wallet).State);
        });
    }

    private class FailingOrderJobService : IOrderJobService
    {
        public string ScheduleCancelOrder(Guid bookingId) => throw new InvalidOperationException("Hangfire is down");
        public Task CancelOrder(Guid bookingId) => Task.CompletedTask;
        public void PaidCheck(string? jobId) { }
        public Task MarkToursAsCompleted() => Task.CompletedTask;
    }
}
