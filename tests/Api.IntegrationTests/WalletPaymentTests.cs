using System.Net;
using Api.IntegrationTests.Infrastructure;
using Application.Contracts.Job;
using Application.Contracts.Persistence;
using Application.Features.Payment;
using Application.Features.Wallet;
using Application.Messaging.Order;
using Domain.Common;
using Domain.Constants;
using Domain.Enum;
using Domain.ValueObject;
using Hangfire;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class WalletPaymentTests(ApiFixture fixture)
{
    [Fact]
    public async Task Order_is_paid_from_the_wallet_like_with_the_provider()
    {
        var (user, client, orderId) = await CreateOrderAsync(150_000);
        using var _ = client;
        var order = await fixture.GetBookingAsync(orderId);
        var money = await MoneySnapshot.TakeAsync(fixture);
        var pool = await GetPoolBalanceAsync();

        var (status, body) = await PayAsync(client, orderId, await fixture.CreateOtpAsync(user.Id));

        Assert.Equal((HttpStatusCode.OK, $"https://client.test/done?code=00&cancel=false&status=PAID&orderCode={order.RefCode}"),
            (status, body));
        Assert.Equal(50_000, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(pool + 100_000, await GetPoolBalanceAsync());
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
        var payment = (await fixture.GetPaymentAsync(orderId))!;
        Assert.Equal((PaymentStatus.Completed, PaymentMethod.InApp, 100_000m), (payment.Status, payment.Method, payment.NetCost));
        var transaction = await fixture.ExecuteDbAsync(db => db.Transactions.AsNoTracking().Include(x => x.Wallet)
            .SingleAsync(x => x.TransactionCode == payment.RefTransactionCode));
        Assert.Equal((user.Id, TransactionType.Payment, 50_000m, $"Thanh toán đơn {order.Code} bằng ví"),
            (transaction.Wallet.UserId, transaction.Type, transaction.AfterTransactionBalance, transaction.Description));
        Assert.DoesNotContain(fixture.Payments.CreatedLinks, x => x.OrderCode == order.RefCode);
        Assert.DoesNotContain(order.RefCode, fixture.Payments.CancelledLinks);
        AssertAnnouncedOnce(order.Code);
        Assert.Equal(DeletedState.StateName, GetJobState(order.CancellationJobId!));
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Wallet_payment_needs_an_unused_code_of_the_authenticator()
    {
        var (user, client, orderId) = await CreateOrderAsync(200_000);
        using var _ = client;
        var second = await client.PlaceOrderAsync(await fixture.CreateTourAsync(await fixture.CreateCompanyAsync()));

        // Set up like a new user: without an authenticator
        Assert.Equal((HttpStatusCode.BadRequest, "OTP is not configured."), await PayAsync(client, orderId, "123456"));
        var code = await fixture.CreateOtpAsync(user.Id);
        var before = await fixture.GetDatabaseStateAsync();
        Assert.Equal((HttpStatusCode.BadRequest, "OTP is required."), await PayAsync(client, orderId, null));
        Assert.Equal((HttpStatusCode.BadRequest, "Invalid OTP."), await PayAsync(client, orderId, "x"));
        // Neither a method that does not exist nor two of them get around it
        Assert.Equal(HttpStatusCode.BadRequest, (await PayAsync(client, orderId, null, method: 7)).Status);
        using var twice = await client.PostAsync("/api/payment", new StringContent(
            $$$"""{"bookingId":"{{{orderId}}}","method":1,"METHOD":0,"responseUrl":{"returnUrl":"https://a.test","cancelUrl":"https://a.test"}}""",
            System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, twice.StatusCode);
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, code)).Status);
        Assert.Equal((HttpStatusCode.BadRequest, "Invalid OTP."), await PayAsync(client, second, code));
        Assert.Equal(100_000, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(BookingStatus.Submitted, (await fixture.GetBookingAsync(second)).Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData((int)PaymentMethod.PayOs)]
    public async Task Without_the_wallet_nothing_changed_for_clients(int? method)
    {
        var (user, client, orderId) = await CreateOrderAsync(100_000);
        using var _ = client;

        var (status, body) = await PayAsync(client, orderId, null, method);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.StartsWith("https://pay.test/", body);
        Assert.Equal(BookingStatus.AwaitingPayment, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Equal(PaymentMethod.PayOs, (await fixture.GetPaymentAsync(orderId))!.Method);
        Assert.Equal(100_000, await fixture.GetBalanceAsync(user.Id));
    }

    [Fact]
    public async Task Too_little_money_changes_nothing()
    {
        var (user, client, orderId) = await CreateOrderAsync(99_999);
        using var _ = client;
        var job = (await fixture.GetBookingAsync(orderId)).CancellationJobId!;
        var code = await fixture.CreateOtpAsync(user.Id);
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.Conflict, (await PayAsync(client, orderId, code)).Status);

        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
        Assert.Equal(ScheduledState.StateName, GetJobState(job));
        // PayOS is still possible
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, null, null)).Status);
    }

    [Fact]
    public async Task Only_an_open_order_of_the_caller_can_be_paid()
    {
        var (user, client, orderId) = await CreateOrderAsync(500_000);
        using var _ = client;
        var (stranger, strangerClient) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var __ = strangerClient;
        await fixture.FundAsync(stranger.Id, 500_000);
        Assert.Equal(HttpStatusCode.NotFound, (await PayAsync(strangerClient, orderId, await fixture.CreateOtpAsync(stranger.Id))).Status);

        var overdue = await client.PlaceOrderAsync(await fixture.CreateTourAsync(await fixture.CreateCompanyAsync()));
        await fixture.ExecuteDbAsync(db => db.TourBookings.Where(x => x.Id == overdue)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, DateTime.UtcNow.AddMinutes(-61))));
        Assert.Equal(HttpStatusCode.BadRequest, await PayOwnAsync(overdue));

        var startedTour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var started = await client.PlaceOrderAsync(startedTour);
        await fixture.MoveScheduleAsync(startedTour, fixture.Clock.VietnamToday.AddDays(-1), fixture.Clock.VietnamToday);
        Assert.Equal(HttpStatusCode.Conflict, await PayOwnAsync(started));

        using var cancelled = await client.SendJsonAsync("PUT", $"/api/order/{orderId}", "remark");
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, await PayOwnAsync(orderId));

        Assert.Equal((500_000, 500_000), (await fixture.GetBalanceAsync(user.Id), await fixture.GetBalanceAsync(stranger.Id)));
        foreach (var id in new[] { orderId, overdue, started }) Assert.Null(await fixture.GetPaymentAsync(id));

        async Task<HttpStatusCode> PayOwnAsync(Guid id) =>
            (await PayAsync(client, id, await fixture.CreateOtpAsync(user.Id))).Status;
    }

    [Fact]
    public async Task Parallel_payments_of_one_order_pay_once()
    {
        var (user, client, orderId) = await CreateOrderAsync(500_000);
        using var _ = client;
        var money = await MoneySnapshot.TakeAsync(fixture);
        var otps = await fixture.CreateOtpsAsync(user.Id);

        // A double click that got two codes, and more of them than there are codes
        var clicks = otps.Select(x => PayAsync(client, orderId, x)).ToList();
        var direct = Enumerable.Range(0, 6).Select(_ => Record.ExceptionAsync(() => PayWithoutOtpAsync(orderId))).ToList();

        Assert.All(await Task.WhenAll(clicks), x => Assert.Equal(HttpStatusCode.OK, x.Status));
        Assert.All(await Task.WhenAll(direct), Assert.Null);
        Assert.Equal(400_000, await fixture.GetBalanceAsync(user.Id));
        AssertAnnouncedOnce((await fixture.GetBookingAsync(orderId)).Code);
        // The answer of a payment with PayOS stays a conflict
        Assert.Equal(HttpStatusCode.Conflict, (await PayAsync(client, orderId, null, null)).Status);
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Money_for_one_order_does_not_pay_two()
    {
        for (var i = 0; i < 5; i++)
        {
            var (user, client, first) = await CreateOrderAsync(100_000);
            using var _ = client;
            var second = await client.PlaceOrderAsync(await fixture.CreateTourAsync(await fixture.CreateCompanyAsync()));
            var money = await MoneySnapshot.TakeAsync(fixture);
            var otps = await fixture.CreateOtpsAsync(user.Id);

            var results = await Task.WhenAll(PayAsync(client, first, otps[0]), PayAsync(client, second, otps[1]));

            Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Select(x => x.Status).Order());
            Assert.Equal(0, await fixture.GetBalanceAsync(user.Id));
            Assert.Equal([BookingStatus.Submitted, BookingStatus.Paid],
                new[] { (await fixture.GetBookingAsync(first)).Status, (await fixture.GetBookingAsync(second)).Status }.Order());
            await money.AssertBalancedAsync(fixture);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Order_with_a_link_can_be_paid_from_the_wallet_and_a_later_transfer_is_credited(bool cancellationFails)
    {
        var (user, client, orderId) = await CreateOrderAsync(100_000);
        using var _ = client;
        var money = await MoneySnapshot.TakeAsync(fixture);
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, null, null)).Status);
        var code = (await fixture.GetBookingAsync(orderId)).RefCode;

        fixture.Payments.FailCancellation = cancellationFails;
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, await fixture.CreateOtpAsync(user.Id))).Status);
        }
        finally
        {
            fixture.Payments.FailCancellation = false;
        }

        Assert.Single(fixture.Payments.CancelledLinks, x => x == code);
        Assert.Equal(PaymentMethod.InApp, (await fixture.GetPaymentAsync(orderId))!.Method);
        Assert.Equal(0, await fixture.GetBalanceAsync(user.Id));

        var reference = Guid.NewGuid().ToString("N");
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => fixture.SendWebhookAsync(code, 100_000, reference)));
        Assert.Equal(100_000, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
        await money.AssertBalancedAsync(fixture);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_that_comes_after_the_wallet_payment_is_not_handed_out(bool creationFails)
    {
        var (user, client, orderId) = await CreateOrderAsync(100_000);
        using var _ = client;
        fixture.Payments.OnCreate = async _ =>
        {
            Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, await fixture.CreateOtpAsync(user.Id))).Status);
            if (creationFails) throw new HttpRequestException("PayOS is down");
        };
        try
        {
            Assert.Equal(creationFails ? HttpStatusCode.BadRequest : HttpStatusCode.Conflict,
                (await PayAsync(client, orderId, null, null)).Status);
        }
        finally
        {
            fixture.Payments.OnCreate = null;
        }

        var order = await fixture.GetBookingAsync(orderId);
        Assert.Equal(BookingStatus.Paid, order.Status);
        Assert.Equal(PaymentStatus.Completed, (await fixture.GetPaymentAsync(orderId))!.Status);
        Assert.Equal(2, fixture.Payments.CancelledLinks.Count(x => x == order.RefCode));
        Assert.Equal(0, await fixture.GetBalanceAsync(user.Id));
    }

    [Theory]
    [InlineData("transfer")]
    [InlineData("expiry")]
    [InlineData("cancellation")]
    public async Task Payment_racing_with_something_else_loses_no_money(string other)
    {
        for (var i = 0; i < 6; i++)
        {
            var (user, client, orderId) = await CreateOrderAsync(100_000);
            using var _ = client;
            await fixture.AddPendingPaymentAsync(orderId);
            var order = await fixture.GetBookingAsync(orderId);
            var money = await MoneySnapshot.TakeAsync(fixture);
            var otp = await fixture.CreateOtpAsync(user.Id);

            var competing = other switch
            {
                "transfer" => TransferAsync(order.RefCode),
                "expiry" => ExpireAsync(orderId),
                _ => CancelOkAsync(client, orderId)
            };
            var (status, body) = await PayAsync(client, orderId, otp);
            await competing;

            Assert.True(status is HttpStatusCode.OK or HttpStatusCode.Conflict, body);
            var final = (await fixture.GetBookingAsync(orderId)).Status;
            var isPaid = other switch
            {
                "transfer" => true,
                "expiry" => status == HttpStatusCode.OK,
                _ => false
            };
            Assert.Equal(isPaid ? BookingStatus.Paid : BookingStatus.Cancelled, final);
            // With the transfer, one of the two paid the order and the other one is in the wallet
            Assert.Equal(other == "transfer" || !isPaid ? 100_000 : 0, await fixture.GetBalanceAsync(user.Id));
            if (isPaid) AssertAnnouncedOnce(order.Code);
            await money.AssertBalancedAsync(fixture);
        }

        async Task TransferAsync(long code) =>
            Assert.Equal(HttpStatusCode.OK, await fixture.SendWebhookAsync(code, 100_000, Guid.NewGuid().ToString("N")));
    }

    [Theory]
    [InlineData(0, 30, 100_000)]
    [InlineData(2, 30, 70_000)]
    [InlineData(2, 3, 0)]
    public async Task Cancellation_refunds_the_wallet_once_by_the_same_policy(int bookedDaysAgo, int startsInDays, int refund)
    {
        var (user, client, orderId) = await CreateOrderAsync(100_000, startsInDays);
        using var _ = client;
        var money = await MoneySnapshot.TakeAsync(fixture);
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, await fixture.CreateOtpAsync(user.Id))).Status);
        await fixture.ExecuteDbAsync(db => db.TourBookings.Where(x => x.Id == orderId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, DateTime.UtcNow.AddDays(-bookedDaysAgo))));

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => CancelAsync(client, orderId)));

        Assert.Single(results, HttpStatusCode.NoContent);
        Assert.Equal(4, results.Count(x => x == HttpStatusCode.Conflict));
        Assert.Equal(refund, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(refund > 0 ? PaymentStatus.Refunded : PaymentStatus.Completed, (await fixture.GetPaymentAsync(orderId))!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await PayAsync(client, orderId, await fixture.CreateOtpAsync(user.Id))).Status);
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Closed_tour_refunds_everything_to_the_wallet()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        await fixture.FundAsync(user.Id, 100_000);
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync(), startsInDays: 1);
        var money = await MoneySnapshot.TakeAsync(fixture);
        var orderId = await client.PlaceOrderAsync(tour);
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, await fixture.CreateOtpAsync(user.Id))).Status);

        using var response = await admin.SendJsonAsync("PUT", $"/api/tour/closetour/{tour.TourId}", "remark");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(100_000, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(BookingStatus.Cancelled, (await fixture.GetBookingAsync(orderId)).Status);
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Wallet_payment_is_settled_once()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var owner = await fixture.CreateUserAsync(ApplicationRole.OPERATOR, companyId);
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        await fixture.FundAsync(user.Id, 100_000);
        var tour = await fixture.CreateTourAsync(companyId);
        var money = await MoneySnapshot.TakeAsync(fixture);
        var orderId = await client.PlaceOrderAsync(tour);
        Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, await fixture.CreateOtpAsync(user.Id))).Status);
        var end = fixture.Clock.VietnamToday.AddDays(-5);
        await fixture.MoveScheduleAsync(tour, end, end);

        for (var i = 0; i < 2; i++)
        {
            await using var scope = fixture.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IOrderJobService>().MarkToursAsCompleted();
        }

        Assert.Equal(90_000, await fixture.GetBalanceAsync(owner.Id));
        Assert.Equal(BookingStatus.Completed, (await fixture.GetBookingAsync(orderId)).Status);
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Order_that_costs_nothing_takes_nothing_from_the_wallet()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var voucher = new Voucher(1_000_000, 0, fixture.Clock.VietnamNow.AddDays(10), 1, "Test", fixture.Clock.GetUtcNow());
        await fixture.ExecuteDbAsync(async db =>
        {
            db.Voucher.Add(voucher);
            await db.SaveChangesAsync();
        });
        var orderId = await client.PlaceOrderAsync(await fixture.CreateTourAsync(await fixture.CreateCompanyAsync()), voucherCode: voucher.Code);

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, await fixture.CreateOtpAsync(user.Id))).Status);
        }

        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Equal(0, await fixture.GetBalanceAsync(user.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Platform_wallet_cannot_pay_an_order_but_its_owner_can_with_the_provider(bool hasLink)
    {
        var owner = await fixture.GetPoolOwnerAsync();
        using var client = await fixture.CreateAuthenticatedClientAsync(owner);
        await fixture.FundAsync(owner.Id, 200_000);
        var orderId = await client.PlaceOrderAsync(await fixture.CreateTourAsync(await fixture.CreateCompanyAsync()));
        if (hasLink) Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, null, null)).Status);
        var order = await fixture.GetBookingAsync(orderId);
        var otp = await fixture.CreateOtpAsync(owner.Id);
        var money = await MoneySnapshot.TakeAsync(fixture);
        var balance = await GetPoolBalanceAsync();
        var transactions = await CountTransactionsAsync();

        var (status, body) = await PayAsync(client, orderId, otp);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("belongs to customers and companies", body);
        Assert.Equal((balance, transactions), (await GetPoolBalanceAsync(), await CountTransactionsAsync()));
        Assert.Equal(order.Status, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Equal(hasLink ? PaymentStatus.Pending : null, (await fixture.GetPaymentAsync(orderId))?.Status);
        Assert.Equal(ScheduledState.StateName, GetJobState(order.CancellationJobId!));
        Assert.DoesNotContain(order.RefCode, fixture.Payments.CancelledLinks);

        // The money comes from outside, so the platform has more afterwards
        if (!hasLink) Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, null, null)).Status);
        Assert.Equal(HttpStatusCode.OK, await fixture.SendWebhookAsync(order.RefCode, 100_000, Guid.NewGuid().ToString("N")));
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Equal((balance + 100_000, transactions + 2), (await GetPoolBalanceAsync(), await CountTransactionsAsync()));
        await money.AssertBalancedAsync(fixture);

        // The refund goes from the platform to its owner, which is the same wallet
        await CancelOkAsync(client, orderId);
        var payment = (await fixture.GetPaymentAsync(orderId))!;
        Assert.Equal((PaymentStatus.Refunded, 100_000m), (payment.Status, payment.RefundedAmount));
        Assert.Equal((balance + 100_000, transactions + 4), (await GetPoolBalanceAsync(), await CountTransactionsAsync()));
        await money.AssertBalancedAsync(fixture);

        Task<int> CountTransactionsAsync() => fixture.ExecuteDbAsync(db => db.Transactions.CountAsync(x => x.Wallet.UserId == owner.Id));
    }

    [Fact]
    public async Task Platform_wallet_is_never_paid_out_to_itself()
    {
        await using var scope = fixture.CreateScope();
        var services = scope.ServiceProvider;
        var poolId = await services.GetRequiredService<IUserRepository>().GetPoolWalletIdAsync();
        var money = await MoneySnapshot.TakeAsync(fixture);
        var balance = await GetPoolBalanceAsync();

        // As if its owner were the operator of the company
        await Assert.ThrowsAsync<BadRequestException>(() => services.GetRequiredService<IUnitOfWork>().ExecuteAsync(() =>
            services.GetRequiredService<WalletLedger>().PayOutAsync(poolId, 1, "Test", default)));

        Assert.Equal(balance, await GetPoolBalanceAsync());
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Owner_of_the_platform_wallet_can_have_an_order_that_costs_nothing()
    {
        var owner = await fixture.GetPoolOwnerAsync();
        using var client = await fixture.CreateAuthenticatedClientAsync(owner);
        var voucher = new Voucher(1_000_000, 0, fixture.Clock.VietnamNow.AddDays(10), 1, "Test", fixture.Clock.GetUtcNow());
        await fixture.ExecuteDbAsync(async db =>
        {
            db.Voucher.Add(voucher);
            await db.SaveChangesAsync();
        });
        var orderId = await client.PlaceOrderAsync(await fixture.CreateTourAsync(await fixture.CreateCompanyAsync()), voucherCode: voucher.Code);
        var balance = await GetPoolBalanceAsync();

        Assert.Equal(HttpStatusCode.OK, (await PayAsync(client, orderId, await fixture.CreateOtpAsync(owner.Id))).Status);

        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Equal(balance, await GetPoolBalanceAsync());
    }

    [Fact]
    public async Task User_without_a_wallet_gets_not_found()
    {
        var (user, client, orderId) = await CreateOrderAsync(1_000);
        using var _ = client;
        var otp = await fixture.CreateOtpAsync(user.Id);
        await fixture.ExecuteDbAsync(db => db.Wallets.Where(x => x.UserId == user.Id).ExecuteDeleteAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await PayAsync(client, orderId, otp)).Status);
        Assert.Equal(BookingStatus.Submitted, (await fixture.GetBookingAsync(orderId)).Status);
    }

    private async Task<(TestUser User, HttpClient Client, Guid OrderId)> CreateOrderAsync(decimal balance, int startsInDays = 30)
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        await fixture.FundAsync(user.Id, balance);
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync(), startsInDays);
        return (user, client, await client.PlaceOrderAsync(tour));
    }

    /// <summary>With the wallet unless told otherwise. A method of null is not sent at all, as by older clients.</summary>
    private static async Task<(HttpStatusCode Status, string Body)> PayAsync(HttpClient client, Guid orderId, string? otp,
        int? method = (int)PaymentMethod.InApp)
    {
        var responseUrl = new { returnUrl = "https://client.test/done", cancelUrl = "https://client.test/cancel" };
        object body = method is null ? new { bookingId = orderId, responseUrl } : new { bookingId = orderId, responseUrl, method };
        using var response = await client.SendJsonAsync("POST", "/api/payment", body, OtpTestExtensions.OtpHeader(otp));
        return (response.StatusCode, (await response.Content.ReadAsStringAsync()).Trim('"'));
    }

    private async Task PayWithoutOtpAsync(Guid orderId)
    {
        await using var scope = fixture.CreateScope();
        await scope.ServiceProvider.GetRequiredService<WalletPayment>().PayAsync(orderId, default);
    }

    private static async Task<HttpStatusCode> CancelAsync(HttpClient client, Guid orderId)
    {
        using var response = await client.SendJsonAsync("PUT", $"/api/order/{orderId}", "remark");
        return response.StatusCode;
    }

    private static async Task CancelOkAsync(HttpClient client, Guid orderId) =>
        Assert.Equal(HttpStatusCode.NoContent, await CancelAsync(client, orderId));

    private async Task ExpireAsync(Guid orderId)
    {
        await using var scope = fixture.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IOrderJobService>().CancelOrder(orderId);
    }

    private void AssertAnnouncedOnce(string orderCode)
    {
        Assert.Single(fixture.Factory.PublishedMessages.OfType<OrderPaidIntegrationEvent>(), x => x.OrderCode == orderCode);
        Assert.Single(fixture.Fcm.UserNotifications, x => x.Body.Contains(orderCode) && x.Title == "Tour đã được đặt thành công");
    }

    private string GetJobState(string jobId)
    {
        using var connection = fixture.Factory.Services.GetRequiredService<JobStorage>().GetConnection();
        return connection.GetStateData(jobId).Name;
    }

    private async Task<decimal> GetPoolBalanceAsync()
    {
        await using var scope = fixture.CreateScope();
        var poolId = await scope.ServiceProvider.GetRequiredService<IUserRepository>().GetPoolWalletIdAsync();
        return await fixture.ExecuteDbAsync(db => db.Wallets.Where(x => x.Id == poolId).Select(x => x.Balance).SingleAsync());
    }
}
