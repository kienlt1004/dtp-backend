using System.Net;
using Api.IntegrationTests.Infrastructure;
using Application.Features.Order.Commands;
using Domain.Constants;
using Domain.DataModel;
using Domain.Entities;
using Domain.Enum;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class OrderTests(ApiFixture fixture)
{
    [Fact]
    public async Task Order_can_be_seen_paid_and_cancelled_only_by_its_owner()
    {
        var (owner, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        using var stranger = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var orderId = await PlaceOrderAsync(client, owner.Id, tour);
        var linkId = await AddPaymentAsync(orderId);
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(stranger, "GET", $"/api/order/{orderId}"));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(stranger, "PUT", $"/api/order/{orderId}", "remark"));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(stranger, "POST", "/api/payment", new
        {
            bookingId = orderId,
            responseUrl = new { returnUrl = "https://client.test", cancelUrl = "https://client.test" }
        }));
        await SendAsync(stranger, "PUT", $"/api/payment/{linkId}");
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        Assert.Equal(HttpStatusCode.OK, await SendAsync(client, "GET", $"/api/order/{orderId}"));
        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(client, "PUT", $"/api/payment/{linkId}"));
        Assert.Equal(BookingStatus.Cancelled, await GetStatusAsync(orderId));
    }

    [Fact]
    public async Task Paid_and_cancelled_orders_notify_only_the_customer()
    {
        var (owner, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var orderId = await PlaceOrderAsync(client, owner.Id, tour);
        await AddPaymentAsync(orderId);
        await AddRefundSettingsAsync();
        var order = await fixture.ExecuteDbAsync(db => db.TourBookings.AsNoTracking().SingleAsync(x => x.Id == orderId));

        // What the payment callback sends after it verified the signature of PayOS
        await using (var scope = fixture.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new PayOrder(order.RefCode, 100_000, "REF"));
        }

        Assert.Equal(BookingStatus.Paid, await GetStatusAsync(orderId));
        var paid = Assert.Single(fixture.Fcm.UserNotifications, x => x.Body.Contains(order.Code));
        Assert.Equal(owner.Id, paid.UserId);

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(client, "PUT", $"/api/order/{orderId}", "remark"));
        var all = fixture.Fcm.UserNotifications.Where(x => x.Body.Contains(order.Code)).ToList();
        Assert.Equal(2, all.Count);
        Assert.All(all, x => Assert.Equal(owner.Id, x.UserId));
        Assert.DoesNotContain(fixture.Fcm.RoleNotifications, x => x.Body.Contains(order.Code));
    }

    [Fact]
    public async Task Forged_payment_callback_changes_nothing()
    {
        var (owner, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        using var anonymous = fixture.CreateClient();
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var orderId = await PlaceOrderAsync(client, owner.Id, tour);
        await AddPaymentAsync(orderId);
        var refCode = await fixture.ExecuteDbAsync(db =>
            db.TourBookings.Where(x => x.Id == orderId).Select(x => x.RefCode).SingleAsync());
        var before = await fixture.GetDatabaseStateAsync();

        await SendAsync(anonymous, "POST", "/api/payment/callback", new
        {
            code = "00", desc = "success", success = true, signature = "forged",
            data = new
            {
                orderCode = refCode, amount = 100_000, description = "x", accountNumber = "1", reference = "REF",
                transactionDateTime = "2025-01-01 00:00:00", currency = "VND", paymentLinkId = "x", code = "00", desc = "ok"
            }
        });

        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
        Assert.Equal(BookingStatus.AwaitingPayment, await GetStatusAsync(orderId));
    }

    [Fact]
    public async Task Basket_changes_apply_only_to_the_own_basket()
    {
        var (owner, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        using var stranger = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var item = new { items = new[] { new { tourScheduleId = tour.ScheduleId, ticketTypeId = tour.TicketTypeId, quantity = 2 } } };

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(client, "POST", "/api/basket", item));
        Assert.Equal(1, await CountItemsAsync());

        await SendAsync(stranger, "DELETE", $"/api/basket/{tour.ScheduleId}");
        await SendAsync(stranger, "DELETE", "/api/basket");
        Assert.Equal(1, await CountItemsAsync());

        Assert.Equal(HttpStatusCode.NoContent, await SendAsync(client, "DELETE", $"/api/basket/{tour.ScheduleId}"));
        Assert.Equal(0, await CountItemsAsync());

        Task<int> CountItemsAsync() => fixture.ExecuteDbAsync(db =>
            db.Baskets.Where(x => x.UserId == owner.Id).SelectMany(x => x.Items).CountAsync());
    }

    [Fact]
    public async Task Device_token_is_stored_for_the_caller()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;

        Assert.Equal(HttpStatusCode.OK, await SendAsync(client, "PUT", "/api/authentication/store-token", "device"));

        Assert.Equal("device", (await fixture.GetUserAsync(user.Id)).FcmToken);
    }

    private async Task<Guid> PlaceOrderAsync(HttpClient client, string userId, TestTour tour)
    {
        Assert.Equal(HttpStatusCode.Created, await SendAsync(client, "POST", "/api/order", new
        {
            tourScheduleId = tour.ScheduleId,
            name = "Guest",
            phoneNumber = "0912345678",
            email = "guest@example.test",
            tickets = new[] { new { ticketTypeId = tour.TicketTypeId, quantity = 1 } }
        }));
        return await fixture.ExecuteDbAsync(db =>
            db.TourBookings.Where(x => x.UserId == userId).Select(x => x.Id).SingleAsync());
    }

    /// <summary>No migration creates these, and cancelling a paid order fails without them.</summary>
    private Task AddRefundSettingsAsync() => fixture.ExecuteDbAsync(async db =>
    {
        db.SystemSetting.AddRange(Enum.GetValues<SettingKey>().Select(key =>
            new SystemSetting { Id = Guid.NewGuid(), SettingCode = SettingCode.Refund, SettingKey = key, SettingValue = 1 }));
        await db.SaveChangesAsync();
    });

    /// <summary>Puts the order in the state it has while the customer is on the PayOS page.</summary>
    private Task<string> AddPaymentAsync(Guid orderId) => fixture.ExecuteDbAsync(async db =>
    {
        var linkId = Guid.NewGuid().ToString("N");
        var order = await db.TourBookings.SingleAsync(x => x.Id == orderId);
        order.WaitingForPayment();
        db.Payments.Add(new Payment(orderId, linkId, 100_000));
        await db.SaveChangesAsync();
        return linkId;
    });

    private Task<BookingStatus> GetStatusAsync(Guid orderId) => fixture.ExecuteDbAsync(db =>
        db.TourBookings.Where(x => x.Id == orderId).Select(x => x.Status).SingleAsync());

    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string url, object? body = null)
    {
        using var response = await client.SendJsonAsync(method, url, body);
        return response.StatusCode;
    }
}
