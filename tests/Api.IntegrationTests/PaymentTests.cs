using System.Net;
using Api.IntegrationTests.Infrastructure;
using Application.Contracts.Persistence;
using Application.Features.Wallet;
using Domain.Common;
using Domain.Constants;
using Domain.Enum;
using Domain.ValueObject;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class PaymentTests(ApiFixture fixture)
{
    [Fact]
    public async Task Repeated_and_parallel_callbacks_pay_once()
    {
        var (user, client, orderId) = await CreateOrderAsync();
        using var _ = client;
        await fixture.AddPendingPaymentAsync(orderId);
        var code = (await fixture.GetBookingAsync(orderId)).RefCode;
        var money = await MoneySnapshot.TakeAsync(fixture);
        var reference = Guid.NewGuid().ToString("N");

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => fixture.SendWebhookAsync(code, 100_000, reference)));
        Assert.All(results, x => Assert.Equal(HttpStatusCode.OK, x));
        Assert.Equal(HttpStatusCode.OK, await fixture.SendWebhookAsync(code, 100_000, reference));

        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
        var payment = (await fixture.GetPaymentAsync(orderId))!;
        Assert.Equal((PaymentStatus.Completed, reference), (payment.Status, payment.RefExternalTransactionCode));
        Assert.Equal(0, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(1, await fixture.ExecuteDbAsync(db => db.PaymentReceipts.CountAsync(x => x.OrderCode == code)));
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Money_that_cannot_pay_the_order_goes_to_the_wallet_once()
    {
        var (user, client, orderId) = await CreateOrderAsync();
        using var _ = client;
        var linkId = await fixture.AddPendingPaymentAsync(orderId);
        var code = (await fixture.GetBookingAsync(orderId)).RefCode;
        var money = await MoneySnapshot.TakeAsync(fixture);

        // Not the price
        var wrong = Guid.NewGuid().ToString("N");
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => fixture.SendWebhookAsync(code, 40_000, wrong)));
        Assert.Equal(40_000, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(BookingStatus.AwaitingPayment, (await fixture.GetBookingAsync(orderId)).Status);

        // After the order was cancelled
        using var cancelled = await client.SendJsonAsync("PUT", $"/api/payment/{linkId}");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.Contains(code, fixture.Payments.CancelledLinks);
        var late = Guid.NewGuid().ToString("N");
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => fixture.SendWebhookAsync(code, 100_000, late)));
        Assert.Equal(HttpStatusCode.OK, await fixture.SendWebhookAsync(code, 100_000, late));

        Assert.Equal(140_000, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(BookingStatus.Cancelled, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Equal(PaymentStatus.Canceled, (await fixture.GetPaymentAsync(orderId))!.Status);
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Second_transfer_for_a_paid_order_goes_to_the_wallet()
    {
        var (user, client, orderId) = await CreateOrderAsync();
        using var _ = client;
        await fixture.AddPendingPaymentAsync(orderId);
        await fixture.PayAsync(orderId);
        var code = (await fixture.GetBookingAsync(orderId)).RefCode;

        Assert.Equal(HttpStatusCode.OK, await fixture.SendWebhookAsync(code, 100_000, Guid.NewGuid().ToString("N")));

        Assert.Equal(100_000, await fixture.GetBalanceAsync(user.Id));
    }

    [Fact]
    public async Task Payment_racing_with_cancellation_loses_no_money()
    {
        for (var i = 0; i < 8; i++)
        {
            var (user, client, orderId) = await CreateOrderAsync();
            using var _ = client;
            await fixture.AddPendingPaymentAsync(orderId);
            var code = (await fixture.GetBookingAsync(orderId)).RefCode;
            var money = await MoneySnapshot.TakeAsync(fixture);

            var paying = fixture.SendWebhookAsync(code, 100_000, Guid.NewGuid().ToString("N"));
            var cancelling = client.SendJsonAsync("PUT", $"/api/order/{orderId}", "remark");
            Assert.Equal(HttpStatusCode.OK, await paying);
            using var response = await cancelling;
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

            // Either refunded, or credited because the cancellation was first
            Assert.Equal(BookingStatus.Cancelled, (await fixture.GetBookingAsync(orderId)).Status);
            Assert.Equal(100_000, await fixture.GetBalanceAsync(user.Id));
            await money.AssertBalancedAsync(fixture);
        }
    }

    [Fact]
    public async Task Callback_for_an_unknown_order_is_accepted_and_a_forged_one_is_not()
    {
        var (_, client, orderId) = await CreateOrderAsync();
        using var _ = client;
        await fixture.AddPendingPaymentAsync(orderId);
        var code = (await fixture.GetBookingAsync(orderId)).RefCode;
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.OK, await fixture.SendWebhookAsync(123, 3_000, "TEST"));
        Assert.Equal(HttpStatusCode.BadRequest, await fixture.SendWebhookAsync(code, 100_000, "REF", "another key"));

        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
    }

    [Fact]
    public async Task Checkout_creates_one_link()
    {
        var (_, client, orderId) = await CreateOrderAsync();
        using var _ = client;
        var code = (await fixture.GetBookingAsync(orderId)).RefCode;

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
        {
            using var response = await client.CheckoutAsync(orderId);
            return response.StatusCode;
        }));

        Assert.Single(results, HttpStatusCode.OK);
        Assert.Equal(4, results.Count(x => x == HttpStatusCode.Conflict));
        var link = Assert.Single(fixture.Payments.CreatedLinks, x => x.OrderCode == code);
        Assert.Equal(100_000, link.Amount);
        Assert.NotNull((await fixture.GetPaymentAsync(orderId))!.PaymentLinkId);
        Assert.Equal(BookingStatus.AwaitingPayment, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Equal(HttpStatusCode.OK, await fixture.SendWebhookAsync(code, 100_000, Guid.NewGuid().ToString("N")));
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
    }

    [Fact]
    public async Task Checkout_can_be_repeated_after_the_provider_failed()
    {
        var (_, client, orderId) = await CreateOrderAsync();
        using var _ = client;
        fixture.Payments.OnCreate = _ => throw new HttpRequestException("PayOS is down");
        try
        {
            using var failed = await client.CheckoutAsync(orderId);
            Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        }
        finally
        {
            fixture.Payments.OnCreate = null;
        }

        Assert.Equal(BookingStatus.Submitted, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Null(await fixture.GetPaymentAsync(orderId));

        using var response = await client.CheckoutAsync(orderId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Link_of_an_order_that_was_cancelled_meanwhile_is_cancelled()
    {
        var (_, client, orderId) = await CreateOrderAsync();
        using var _ = client;
        // Succeeds at once, so no lock is held while PayOS is called
        fixture.Payments.OnCreate = async _ =>
        {
            using var cancelled = await client.SendJsonAsync("PUT", $"/api/order/{orderId}", "remark");
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        };
        try
        {
            using var response = await client.CheckoutAsync(orderId);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }
        finally
        {
            fixture.Payments.OnCreate = null;
        }

        var order = await fixture.GetBookingAsync(orderId);
        Assert.Equal(BookingStatus.Cancelled, order.Status);
        Assert.Equal(2, fixture.Payments.CancelledLinks.Count(x => x == order.RefCode));
    }

    [Fact]
    public async Task Order_that_costs_nothing_is_paid_without_the_provider()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var voucher = new Voucher(1_000_000, 0, fixture.Clock.VietnamNow.AddDays(10), 1, "Test", fixture.Clock.GetUtcNow());
        await fixture.ExecuteDbAsync(async db =>
        {
            db.Voucher.Add(voucher);
            await db.SaveChangesAsync();
        });
        var orderId = await client.PlaceOrderAsync(tour, voucherCode: voucher.Code);
        var order = await fixture.GetBookingAsync(orderId);

        using var response = await client.CheckoutAsync(orderId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("https://client.test/done?code=00", (await response.Content.ReadAsStringAsync()).Trim('"'));
        Assert.DoesNotContain(fixture.Payments.CreatedLinks, x => x.OrderCode == order.RefCode);
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Equal(PaymentStatus.Completed, (await fixture.GetPaymentAsync(orderId))!.Status);
        Assert.Equal(0, await fixture.GetBalanceAsync(user.Id));
    }

    [Fact]
    public async Task Paid_payment_cannot_be_cancelled()
    {
        var (_, client, orderId) = await CreateOrderAsync();
        using var _ = client;
        var linkId = await fixture.AddPendingPaymentAsync(orderId);
        await fixture.PayAsync(orderId);

        using var response = await client.SendJsonAsync("PUT", $"/api/payment/{linkId}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Equal(PaymentStatus.Completed, (await fixture.GetPaymentAsync(orderId))!.Status);
    }

    [Fact]
    public async Task Order_is_cancelled_even_when_its_link_cannot_be()
    {
        var (_, client, orderId) = await CreateOrderAsync();
        using var _ = client;
        await fixture.AddPendingPaymentAsync(orderId);
        fixture.Payments.FailCancellation = true;
        try
        {
            using var response = await client.SendJsonAsync("PUT", $"/api/order/{orderId}", "remark");
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
        finally
        {
            fixture.Payments.FailCancellation = false;
        }

        Assert.Equal(BookingStatus.Cancelled, (await fixture.GetBookingAsync(orderId)).Status);
    }

    /// <summary>Not through the API, because there every withdrawal needs a new code of the authenticator.</summary>
    [Fact]
    public async Task Parallel_withdrawals_cannot_overdraw()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var money = await MoneySnapshot.TakeAsync(fixture);
        await fixture.FundAsync(user.Id, 100_000);

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var scope = fixture.CreateScope();
            var ledger = scope.ServiceProvider.GetRequiredService<WalletLedger>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            return await Record.ExceptionAsync(() =>
                unitOfWork.ExecuteAsync(() => ledger.WithdrawAsync(user.Id, 30_000, default)));
        }));

        Assert.Equal(3, results.Count(x => x is null));
        Assert.All(results.OfType<Exception>(), x => Assert.IsType<ConflictException>(x));
        Assert.Equal(10_000, await fixture.GetBalanceAsync(user.Id));
        await money.AssertBalancedAsync(fixture);
    }

    private async Task<(TestUser User, HttpClient Client, Guid OrderId)> CreateOrderAsync()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        return (user, client, await client.PlaceOrderAsync(tour));
    }
}
