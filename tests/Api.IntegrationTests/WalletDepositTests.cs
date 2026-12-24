using System.Net;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Application.Contracts.Job;
using Application.Contracts.Payments;
using Domain.Constants;
using Domain.Entities;
using Domain.Enum;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class WalletDepositTests(ApiFixture fixture)
{
    [Fact]
    public async Task Deposit_is_credited_once_however_often_it_is_reported()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var money = await MoneySnapshot.TakeAsync(fixture);

        var (link, url) = await DepositAsync(user, client, 50_000);

        Assert.Equal((50_000m, "https://client.test/done", "https://client.test/cancel"), (link.Amount, link.ReturnUrl, link.CancelUrl));
        Assert.InRange(link.OrderCode, 1, (1L << 53) - 1);
        var pending = await GetDepositAsync(client, link.OrderCode);
        Assert.Equal((DepositStatus.Pending, 0m, url), (Status(pending), pending.GetProperty("receivedAmount").GetDecimal(),
            pending.GetProperty("checkoutUrl").GetString()));
        Assert.Equal(0, await fixture.GetBalanceAsync(user.Id));

        var reference = NewReference();
        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => fixture.SendWebhookAsync(link.OrderCode, 50_000, reference)));
        Assert.All(results, x => Assert.Equal(HttpStatusCode.OK, x));
        Assert.Equal(HttpStatusCode.OK, await fixture.SendWebhookAsync(link.OrderCode, 50_000, reference));

        Assert.Equal(50_000, await fixture.GetBalanceAsync(user.Id));
        var completed = await GetDepositAsync(client, link.OrderCode);
        Assert.Equal((DepositStatus.Completed, 50_000m), (Status(completed), completed.GetProperty("receivedAmount").GetDecimal()));
        Assert.Equal(JsonValueKind.Null, completed.GetProperty("checkoutUrl").ValueKind);
        using var history = await client.GetAsync("/api/wallet/transaction");
        var entry = Assert.Single((await history.ReadJsonAsync()).EnumerateArray());
        Assert.Equal(((int)TransactionType.Deposit, $"Nạp tiền vào ví, mã nạp {link.OrderCode}"),
            (entry.GetProperty("type").GetInt32(), entry.GetProperty("description").GetString()));
        var notification = Assert.Single(fixture.Fcm.UserNotifications, x => x.Body.Contains(link.OrderCode.ToString()));
        Assert.Equal(user.Id, notification.UserId);
        Assert.Contains("50,000", notification.Body);
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task What_arrives_counts_and_not_what_was_asked_for()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var money = await MoneySnapshot.TakeAsync(fixture);
        var (link, _) = await DepositAsync(user, client, 50_000);

        // Too little, then the rest twice, all at once and repeated
        var transfers = new[] { (20_000, NewReference()), (30_000, NewReference()), (30_000, NewReference()) };
        var results = await Task.WhenAll(transfers.Concat(transfers).Concat(transfers)
            .Select(x => fixture.SendWebhookAsync(link.OrderCode, x.Item1, x.Item2)));

        Assert.All(results, x => Assert.Equal(HttpStatusCode.OK, x));
        Assert.Equal(80_000, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(80_000, (await GetDepositAsync(client, link.OrderCode)).GetProperty("receivedAmount").GetDecimal());
        Assert.Equal(3, await fixture.ExecuteDbAsync(db => db.PaymentReceipts.CountAsync(x => x.OrderCode == link.OrderCode)));
        Assert.Equal(HttpStatusCode.OK, await fixture.SendWebhookAsync(link.OrderCode, 0, NewReference()));
        Assert.Equal(80_000, await fixture.GetBalanceAsync(user.Id));
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Abandoned_deposit_expires_and_late_money_is_still_credited_once()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var money = await MoneySnapshot.TakeAsync(fixture);
        var (link, _) = await DepositAsync(user, client, 50_000);
        await AssertExpirationIsScheduledAsync(link.OrderCode);

        await ExpireAsync(link.OrderCode);
        await ExpireAsync(link.OrderCode);

        Assert.Equal(DepositStatus.Expired, Status(await GetDepositAsync(client, link.OrderCode)));
        Assert.Single(fixture.Payments.CancelledLinks, x => x == link.OrderCode);
        var late = NewReference();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => fixture.SendWebhookAsync(link.OrderCode, 50_000, late)));
        Assert.Equal(50_000, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(DepositStatus.Completed, Status(await GetDepositAsync(client, link.OrderCode)));

        // A paid deposit does not expire
        await ExpireAsync(link.OrderCode);
        Assert.Equal(DepositStatus.Completed, Status(await GetDepositAsync(client, link.OrderCode)));
        Assert.Single(fixture.Payments.CancelledLinks, x => x == link.OrderCode);
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Transfer_racing_with_the_expiry_is_credited()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var money = await MoneySnapshot.TakeAsync(fixture);
        for (var i = 1; i <= 5; i++)
        {
            var (link, _) = await DepositAsync(user, client, 10_000);
            var paying = fixture.SendWebhookAsync(link.OrderCode, 10_000, NewReference());
            await ExpireAsync(link.OrderCode);

            Assert.Equal(HttpStatusCode.OK, await paying);
            Assert.Equal(DepositStatus.Completed, Status(await GetDepositAsync(client, link.OrderCode)));
            Assert.Equal(10_000 * i, await fixture.GetBalanceAsync(user.Id));
        }

        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Forged_report_changes_nothing()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var (link, _) = await DepositAsync(user, client, 50_000);
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.BadRequest, await fixture.SendWebhookAsync(link.OrderCode, 50_000, "REF", "another key"));

        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
    }

    [Fact]
    public async Task Deposits_and_bookings_are_told_apart_by_their_records()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var orderId = await client.PlaceOrderAsync(await fixture.CreateTourAsync(await fixture.CreateCompanyAsync()));
        using var checkout = await client.CheckoutAsync(orderId);
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        var order = await fixture.GetBookingAsync(orderId);
        var money = await MoneySnapshot.TakeAsync(fixture);
        // The price of the booking, so only the code tells them apart
        var (link, _) = await DepositAsync(user, client, 100_000);
        var reference = NewReference();

        var results = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(i => fixture.SendWebhookAsync(i % 2 == 0 ? link.OrderCode : order.RefCode, 100_000, reference)));

        Assert.All(results, x => Assert.Equal(HttpStatusCode.OK, x));
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);
        Assert.Equal(DepositStatus.Completed, Status(await GetDepositAsync(client, link.OrderCode)));
        Assert.Equal(100_000, await fixture.GetBalanceAsync(user.Id));
        await money.AssertBalancedAsync(fixture);
    }

    /// <summary>The test webhooks all have the same time of transfer.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transfers_without_a_reference_in_the_same_second_all_count_once(bool withDeposit)
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var orderIds = new List<Guid>();
        for (var i = 0; i < (withDeposit ? 1 : 2); i++)
        {
            var orderId = await client.PlaceOrderAsync(tour);
            await fixture.AddPendingPaymentAsync(orderId);
            orderIds.Add(orderId);
        }

        var money = await MoneySnapshot.TakeAsync(fixture);
        var codes = new List<long>();
        foreach (var id in orderIds) codes.Add((await fixture.GetBookingAsync(id)).RefCode);
        if (withDeposit) codes.Add((await DepositAsync(user, client, 100_000)).Link.OrderCode);

        foreach (var code in codes.Concat(codes))
        {
            Assert.Equal(HttpStatusCode.OK, await fixture.SendWebhookAsync(code, 100_000, ""));
        }

        foreach (var id in orderIds) Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(id)).Status);
        Assert.Equal(withDeposit ? 100_000 : 0, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(2, await fixture.ExecuteDbAsync(db => db.PaymentReceipts.CountAsync(x => codes.Contains(x.OrderCode))));
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task One_code_cannot_mean_a_booking_and_a_deposit()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var bookingCode = (await fixture.GetBookingAsync(await client.PlaceOrderAsync(tour))).RefCode;

        await Assert.ThrowsAsync<DbUpdateException>(() => fixture.ExecuteDbAsync(async db =>
        {
            db.DepositRequests.Add(new DepositRequest(user.Id, new OrderCode(bookingCode), 10_000, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }));

        // Neither the application nor the database accepts a code that was not allocated
        var error = await Record.ExceptionAsync(() => fixture.ExecuteDbAsync(db =>
            db.TourBookings.Where(x => x.RefCode == bookingCode).ExecuteUpdateAsync(s => s.SetProperty(x => x.RefCode, 5L))));
        Assert.NotNull(error);
    }

    [Fact]
    public async Task Deposit_needs_an_unused_code_of_the_authenticator()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var code = await fixture.CreateOtpAsync(user.Id);
        var links = fixture.Payments.CreatedLinks.Count;

        Assert.Equal((HttpStatusCode.BadRequest, "OTP is required."), await SendAsync(client, null, 10_000));
        Assert.Equal((HttpStatusCode.BadRequest, "Invalid OTP."), await SendAsync(client, "x", 10_000));
        Assert.Equal(links, fixture.Payments.CreatedLinks.Count);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, code, 10_000)).Status);
        Assert.Equal((HttpStatusCode.BadRequest, "Invalid OTP."), await SendAsync(client, code, 10_000));
        Assert.Equal(links + 1, fixture.Payments.CreatedLinks.Count);
    }

    [Theory]
    [InlineData(-10_000, false)]
    [InlineData(0, false)]
    [InlineData(9_999, false)]
    [InlineData(10_000.5, false)]
    [InlineData(10_000, true)]
    [InlineData(50_000_000, true)]
    [InlineData(50_000_001, false)]
    [InlineData(1e20, false)]
    public async Task Amount_has_limits(double amount, bool isAccepted)
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;

        var (status, body) = await SendAsync(client, await fixture.CreateOtpAsync(user.Id), (decimal)amount);

        Assert.True(status == (isAccepted ? HttpStatusCode.OK : HttpStatusCode.BadRequest), body);
        Assert.Equal(isAccepted ? 1 : 0, await CountAsync(user));
    }

    [Fact]
    public async Task Open_deposits_are_limited_also_for_parallel_requests()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var codes = new List<long>();
        for (var i = 0; i < 4; i++) codes.Add((await DepositAsync(user, client, 10_000)).Link.OrderCode);

        var otps = await fixture.CreateOtpsAsync(user.Id);
        var results = await Task.WhenAll(otps.Select(x => SendAsync(client, x, 10_000)));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Select(x => x.Status).Order());
        Assert.Equal(5, await CountAsync(user));

        // Paid and expired ones do not count
        await fixture.SendWebhookAsync(codes[0], 10_000, NewReference());
        await DepositAsync(user, client, 10_000);
        await ExpireAsync(codes[1]);
        await DepositAsync(user, client, 10_000);
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, await fixture.CreateOtpAsync(user.Id), 10_000)).Status);

        // Also when the job did not run
        await fixture.ExecuteDbAsync(db => db.DepositRequests.Where(x => x.OrderCode == codes[2])
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, DateTime.UtcNow.AddSeconds(-1))));
        Assert.Equal(DepositStatus.Expired, Status(await GetDepositAsync(client, codes[2])));
        await DepositAsync(user, client, 10_000);
    }

    [Fact]
    public async Task Failure_of_the_provider_leaves_nothing_open_and_can_be_repeated()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var money = await MoneySnapshot.TakeAsync(fixture);
        long failedCode = 0;
        fixture.Payments.OnCreate = async request =>
        {
            failedCode = request.OrderCode;
            // Works at once, so no lock is held while PayOS is called, and the webhook would already know the code
            await fixture.FundAsync(user.Id, 1_000);
            Assert.Equal(DepositStatus.Pending, Status(await GetDepositAsync(client, failedCode)));
            throw new HttpRequestException("PayOS is down");
        };
        try
        {
            for (var i = 0; i < 6; i++)
            {
                Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(client, await fixture.CreateOtpAsync(user.Id), 10_000)).Status);
            }
        }
        finally
        {
            fixture.Payments.OnCreate = null;
        }

        Assert.Equal(6_000, await fixture.GetBalanceAsync(user.Id));
        Assert.Equal(DepositStatus.Failed, Status(await GetDepositAsync(client, failedCode)));
        Assert.Contains(failedCode, fixture.Payments.CancelledLinks);
        await DepositAsync(user, client, 10_000);

        // The provider had created the link after all, and somebody paid it
        await fixture.SendWebhookAsync(failedCode, 10_000, NewReference());
        Assert.Equal(16_000, await fixture.GetBalanceAsync(user.Id));
        await money.AssertBalancedAsync(fixture);
    }

    [Fact]
    public async Task Link_that_comes_after_the_expiry_is_cancelled()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        long code = 0;
        fixture.Payments.OnCreate = request => ExpireAsync(code = request.OrderCode);
        try
        {
            Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(client, await fixture.CreateOtpAsync(user.Id), 10_000)).Status);
        }
        finally
        {
            fixture.Payments.OnCreate = null;
        }

        Assert.Equal(DepositStatus.Expired, Status(await GetDepositAsync(client, code)));
        Assert.Equal(2, fixture.Payments.CancelledLinks.Count(x => x == code));
    }

    [Fact]
    public async Task Deposits_are_private()
    {
        var (user, client) = await CreateUserAsync();
        var (_, stranger) = await CreateUserAsync();
        using var _ = client;
        using var __ = stranger;
        var first = (await DepositAsync(user, client, 10_000)).Link.OrderCode;
        var second = (await DepositAsync(user, client, 20_000)).Link.OrderCode;

        using var refused = await stranger.GetAsync($"/api/wallet/deposit/{first}");
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal("[]", await stranger.GetStringAsync("/api/wallet/deposit"));
        using var list = await client.GetAsync("/api/wallet/deposit");
        Assert.Equal([second, first], (await list.ReadJsonAsync()).EnumerateArray().Select(x => x.GetProperty("orderCode").GetInt64()));
    }

    [Fact]
    public async Task User_without_a_wallet_gets_not_found()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var otp = await fixture.CreateOtpAsync(user.Id);
        await fixture.ExecuteDbAsync(db => db.Wallets.Where(x => x.UserId == user.Id).ExecuteDeleteAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, otp, 10_000)).Status);
        Assert.Equal(0, await CountAsync(user));
    }

    [Fact]
    public async Task Addresses_can_come_from_the_settings()
    {
        var (user, client) = await CreateUserAsync();
        using var _ = client;
        var (status, body) = await SendAsync(client, await fixture.CreateOtpAsync(user.Id), 10_000, withUrls: false);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("responseUrl is required", body);

        var settings = new Dictionary<string, string>(fixture.Settings)
        {
            ["Environment:Deposit:ReturnUrl"] = "https://default.test/done",
            ["Environment:Deposit:CancelUrl"] = "https://default.test/cancel",
            ["Environment:Deposit:MinAmount"] = "20000"
        };
        await using var factory = new DtpWebApplicationFactory(settings);
        using var other = factory.CreateClient();
        other.BaseAddress = new Uri("https://localhost");
        other.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(other, await fixture.CreateOtpAsync(user.Id), 19_999, false)).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(other, await fixture.CreateOtpAsync(user.Id), 20_000, false)).Status);
        var link = Assert.Single(factory.Payments.CreatedLinks);
        Assert.Equal(("https://default.test/done", "https://default.test/cancel"), (link.ReturnUrl, link.CancelUrl));
    }

    [Fact]
    public async Task Senseless_limits_stop_the_start()
    {
        var settings = new Dictionary<string, string>(fixture.Settings) { ["Environment:Deposit:MaxAmount"] = "1" };
        await using var factory = new DtpWebApplicationFactory(settings);

        Assert.Throws<OptionsValidationException>(() => factory.Server);
    }

    private async Task<(TestUser User, HttpClient Client)> CreateUserAsync() =>
        await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);

    private async Task<(PaymentLinkRequest Link, string Url)> DepositAsync(TestUser user, HttpClient client, int amount)
    {
        var (status, body) = await SendAsync(client, await fixture.CreateOtpAsync(user.Id), amount);
        Assert.True(status == HttpStatusCode.OK, body);
        var code = await fixture.ExecuteDbAsync(db =>
            db.DepositRequests.Where(x => x.CheckoutUrl == body).Select(x => x.OrderCode).SingleAsync());
        return (fixture.Payments.CreatedLinks.Single(x => x.OrderCode == code), body);
    }

    private static async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpClient client, string? otp, decimal amount,
        bool withUrls = true)
    {
        var responseUrl = new { returnUrl = "https://client.test/done", cancelUrl = "https://client.test/cancel" };
        using var response = await client.SendJsonAsync("POST", "/api/wallet/deposit",
            withUrls ? new { amount, responseUrl } : new { amount }, OtpTestExtensions.OtpHeader(otp));
        return (response.StatusCode, (await response.Content.ReadAsStringAsync()).Trim('"'));
    }

    private static async Task<JsonElement> GetDepositAsync(HttpClient client, long orderCode)
    {
        using var response = await client.GetAsync($"/api/wallet/deposit/{orderCode}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadJsonAsync();
    }

    private static DepositStatus Status(JsonElement deposit) => (DepositStatus)deposit.GetProperty("status").GetInt32();

    private async Task ExpireAsync(long orderCode)
    {
        var id = await fixture.ExecuteDbAsync(db =>
            db.DepositRequests.Where(x => x.OrderCode == orderCode).Select(x => x.Id).SingleAsync());
        await using var scope = fixture.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IDepositJobService>().ExpireDeposit(id);
    }

    private async Task AssertExpirationIsScheduledAsync(long orderCode)
    {
        var id = await fixture.ExecuteDbAsync(db =>
            db.DepositRequests.Where(x => x.OrderCode == orderCode).Select(x => x.Id).SingleAsync());
        var jobs = fixture.Factory.Services.GetRequiredService<JobStorage>().GetMonitoringApi().ScheduledJobs(0, int.MaxValue);
        var job = Assert.Single(jobs, x => id.Equals(x.Value.Job?.Args.FirstOrDefault())).Value;
        Assert.Equal(nameof(IDepositJobService.ExpireDeposit), job.Job.Method.Name);
        Assert.InRange(job.EnqueueAt, DateTime.UtcNow.AddMinutes(58), DateTime.UtcNow.AddMinutes(61));
    }

    private Task<int> CountAsync(TestUser user) =>
        fixture.ExecuteDbAsync(db => db.DepositRequests.CountAsync(x => x.UserId == user.Id));

    private static string NewReference() => Guid.NewGuid().ToString("N");
}
