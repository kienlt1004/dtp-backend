using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Application.Contracts.Persistence;
using Application.Features.Order.Commands;
using Domain.Constants;
using Domain.Entities;
using Domain.Enum;
using Infrastructure.Contexts;
using Infrastructure.Repositories.MessageBroker;
using MediatR;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests.Infrastructure;

public record TestTour(Guid TourId, Guid ScheduleId, Guid TicketTypeId, Guid CompanyId);

public static class TestData
{
    /// <summary>A tour with one ticket type and one schedule. It starts in 30 days unless told otherwise.</summary>
    public static async Task<TestTour> CreateTourAsync(this ApiFixture fixture, Guid companyId, int startsInDays = 30,
        int capacity = 100, decimal price = 100_000, int minimumQuantity = 1)
    {
        var tour = new Tour($"Tour {Guid.NewGuid():N}", companyId, null, "Description", "CODE", "About", null, null);
        var ticketType = new TicketType(price, minimumQuantity, TicketKind.Adult, tour.Id);
        var day = fixture.Clock.VietnamToday.AddDays(startsInDays);
        var schedule = new TourSchedule(tour.Id, day, day);
        schedule.AddTicket(new TourScheduleTicket(price, capacity, ticketType.Id, schedule.Id));
        tour.Tickets.Add(ticketType);
        tour.TourSchedules.Add(schedule);

        await fixture.ExecuteDbAsync(async db =>
        {
            db.Tours.Add(tour);
            await db.SaveChangesAsync();
        });
        return new TestTour(tour.Id, schedule.Id, ticketType.Id, companyId);
    }

    /// <summary>Moves the schedule, for example into the past after it was booked.</summary>
    public static Task MoveScheduleAsync(this ApiFixture fixture, TestTour tour, DateTime? openDate, DateTime? closeDate) =>
        fixture.ExecuteDbAsync(db => db.TourSchedules.Where(x => x.Id == tour.ScheduleId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.OpenDate, openDate)
            .SetProperty(x => x.CloseDate, closeDate)));

    public static object OrderRequest(TestTour tour, int quantity = 1, string? voucherCode = null) => new
    {
        tourScheduleId = tour.ScheduleId,
        name = "Guest",
        phoneNumber = "0912345678",
        email = "guest@example.test",
        voucherCode,
        tickets = new[] { new { ticketTypeId = tour.TicketTypeId, quantity } }
    };

    public static async Task<Guid> PlaceOrderAsync(this HttpClient client, TestTour tour, int quantity = 1,
        string? voucherCode = null)
    {
        using var response = await client.SendJsonAsync("POST", "/api/order", OrderRequest(tour, quantity, voucherCode));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.ReadJsonAsync()).GetProperty("id").GetGuid();
    }

    /// <summary>Puts the order in the state it has while the customer is on the PayOS page.</summary>
    public static Task<string> AddPendingPaymentAsync(this ApiFixture fixture, Guid orderId) =>
        fixture.ExecuteDbAsync(async db =>
        {
            var linkId = Guid.NewGuid().ToString("N");
            var order = await db.TourBookings.Include(x => x.Tickets).SingleAsync(x => x.Id == orderId);
            order.WaitingForPayment();
            db.Payments.Add(new Payment(orderId, linkId, order.NetCost()));
            await db.SaveChangesAsync();
            return linkId;
        });

    /// <summary>What the payment callback sends after it verified the signature of PayOS.</summary>
    public static async Task PayAsync(this ApiFixture fixture, Guid orderId, int? amount = null, string? reference = null)
    {
        var order = await fixture.GetBookingAsync(orderId);
        await using var scope = fixture.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(
            new PayOrder(order.RefCode, amount ?? (int)order.NetCost(), reference ?? Guid.NewGuid().ToString("N")));
    }

    public static Task<HttpResponseMessage> CheckoutAsync(this HttpClient client, Guid orderId) =>
        client.SendJsonAsync("POST", "/api/payment", new
        {
            bookingId = orderId,
            responseUrl = new { returnUrl = "https://client.test/done", cancelUrl = "https://client.test/cancel" }
        });

    /// <summary>Sends a payment callback with a real signature.</summary>
    public static async Task<HttpStatusCode> SendWebhookAsync(this ApiFixture fixture, long orderCode, int amount,
        string reference, string? checksumKey = null)
    {
        using var client = fixture.CreateClient();
        using var response = await client.SendJsonAsync("POST", "/api/payment/callback", RecordingPaymentGateway.CreateWebhook(
            checksumKey ?? fixture.Settings["Environment:PayOS:ChecksumKey"], orderCode, amount, reference));
        return response.StatusCode;
    }

    /// <summary>The shared seeded account whose wallet is that of the platform.</summary>
    public static async Task<TestUser> GetPoolOwnerAsync(this ApiFixture fixture)
    {
        await using var scope = fixture.CreateScope();
        var poolId = await scope.ServiceProvider.GetRequiredService<IUserRepository>().GetPoolWalletIdAsync();
        var owner = await fixture.ExecuteDbAsync(db => db.Users.AsNoTracking().SingleAsync(x => x.Wallet.Id == poolId));
        return new TestUser(owner.Id, owner.UserName!, owner.Email!, fixture.AdminPassword, ApplicationRole.ADMIN, null);
    }

    /// <summary>Runs the action while the platform has no money.</summary>
    public static async Task WithEmptyPoolAsync(this ApiFixture fixture, Func<Task> action)
    {
        await using var scope = fixture.CreateScope();
        var poolId = await scope.ServiceProvider.GetRequiredService<IUserRepository>().GetPoolWalletIdAsync();
        var balance = await fixture.ExecuteDbAsync(db =>
            db.Wallets.Where(x => x.Id == poolId).Select(x => x.Balance).SingleAsync());
        await SetAsync(0);
        try
        {
            await action();
        }
        finally
        {
            await SetAsync(balance);
        }

        Task SetAsync(decimal value) => fixture.ExecuteDbAsync(db =>
            db.Wallets.Where(x => x.Id == poolId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Balance, value)));
    }

    public static async Task<Guid> CreatePaidOrderAsync(this ApiFixture fixture, HttpClient client, TestTour tour,
        int quantity = 1)
    {
        var orderId = await client.PlaceOrderAsync(tour, quantity);
        await fixture.AddPendingPaymentAsync(orderId);
        await fixture.PayAsync(orderId);
        return orderId;
    }

    public static Task<TourBooking> GetBookingAsync(this ApiFixture fixture, Guid orderId) => fixture.ExecuteDbAsync(db =>
        db.TourBookings.AsNoTracking().Include(x => x.Tickets).SingleAsync(x => x.Id == orderId));

    public static Task<Payment?> GetPaymentAsync(this ApiFixture fixture, Guid orderId) => fixture.ExecuteDbAsync(db =>
        db.Payments.AsNoTracking().SingleOrDefaultAsync(x => x.BookingId == orderId));

    public static async Task<decimal> GetBalanceAsync(this ApiFixture fixture, string userId) =>
        (await fixture.GetUserAsync(userId)).Wallet.Balance;

    /// <summary>Puts money into a wallet together with the transaction that explains it.</summary>
    public static Task FundAsync(this ApiFixture fixture, string userId, decimal amount) =>
        fixture.ExecuteInTransactionAsync(async db =>
            (await db.Users.Include(x => x.Wallet).SingleAsync(x => x.Id == userId)).Wallet.Deposit(amount));

    /// <summary>For changes with domain events, which are only allowed in a transaction. It also saves.</summary>
    public static async Task ExecuteInTransactionAsync(this ApiFixture fixture, Func<DtpDbContext, Task> action)
    {
        await using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DtpDbContext>();
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(() => action(db));
    }

    public static async Task<Guid> CreateBookingAsync(this ApiFixture fixture, string userId, TestTour tour,
        BookingStatus status)
    {
        return await fixture.ExecuteDbAsync(async db =>
        {
            var schedule = await db.TourSchedules.SingleAsync(x => x.Id == tour.ScheduleId);
            var booking = new TourBooking(userId, tour.ScheduleId, schedule, "Guest", "0912345678", "guest@example.test");
            db.TourBookings.Add(booking);
            db.Entry(booking).Property(x => x.Status).CurrentValue = status;
            await db.SaveChangesAsync();
            return booking.Id;
        });
    }

    public static Task<User> GetUserAsync(this ApiFixture fixture, string userId) =>
        fixture.ExecuteDbAsync(db => db.Users.AsNoTracking().Include(x => x.Wallet).SingleAsync(x => x.Id == userId));

    public static Task UpdateUserAsync(this ApiFixture fixture, string userId, Action<User> change) =>
        fixture.ExecuteDbAsync(async db =>
        {
            change(await db.Users.Include(x => x.Wallet).SingleAsync(x => x.Id == userId));
            await db.SaveChangesAsync();
        });

    /// <summary>Follows a confirmation link the way a client does: it decodes the query value once.</summary>
    public static async Task ConfirmAsync(this ApiFixture fixture, string confirmUrl)
    {
        using var client = fixture.CreateClient();
        using var response = await client.SendJsonAsync("POST", "/api/authentication/confirmation",
            new { confirmationToken = GetConfirmationToken(confirmUrl) });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    public static string GetConfirmationToken(string confirmUrl) =>
        QueryHelpers.ParseQuery(new Uri(confirmUrl).Query)["confirmationToken"].Single()!;

    /// <summary>
    /// Checksum of every table, to prove that a rejected request changed nothing anywhere. The rows of the outbox change
    /// when they are sent in the background, so there only the newest one counts.
    /// </summary>
    public static async Task<string> GetDatabaseStateAsync(this ApiFixture fixture) =>
        await fixture.ExecuteDbAsync(async db =>
        {
            var tables = db.Model.GetEntityTypes().Where(x => x.ClrType != typeof(OutboxMessage)).Select(x => x.GetTableName()).Where(x => x != null).Distinct().Order();
            var connection = db.Database.GetDbConnection();
            await db.Database.OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CHECKSUM TABLE {string.Join(", ", tables.Select(x => $"`{x}`"))}";

            var state = new StringBuilder();
            state.AppendLine($"Outbox={await db.OutboxMessages.MaxAsync(x => (long?)x.Id)}");
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) state.AppendLine($"{reader.GetValue(0)}={reader.GetValue(1)}");
            return state.ToString();
        });

    public static async Task<HttpResponseMessage> SendJsonAsync(this HttpClient client, string method, string url,
        object? body = null, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType());
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return await client.SendAsync(request);
    }

    public static async Task<JsonElement> ReadJsonAsync(this HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }
}
