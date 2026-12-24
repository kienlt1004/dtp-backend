using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Application.Contracts.EventBus;
using Application.Contracts.Persistence;
using Application.Messaging;
using Application.Messaging.Order;
using Application.Messaging.Wallet;
using Domain.Constants;
using Domain.Enum;
using Infrastructure.Common.Settings;
using Infrastructure.Repositories.MessageBroker;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class OutboxTests(ApiFixture fixture)
{
    [Fact]
    public async Task Payment_is_saved_while_the_broker_is_down_and_its_message_arrives_later()
    {
        var (_, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var orderId = await client.PlaceOrderAsync(await fixture.CreateTourAsync(await fixture.CreateCompanyAsync()));
        await fixture.AddPendingPaymentAsync(orderId);
        var order = await fixture.GetBookingAsync(orderId);

        // A consumer of the old contract: it only gets the message when its type name in RabbitMQ is unchanged
        var received = new ConcurrentQueue<OrderPaidIntegrationEvent>();
        var consumer = fixture.Factory.Services.GetRequiredService<IBusControl>().ConnectReceiveEndpoint(
            $"test-{Guid.NewGuid():N}", endpoint => endpoint.Handler<OrderPaidIntegrationEvent>(context =>
            {
                received.Enqueue(context.Message);
                return Task.CompletedTask;
            }));
        await consumer.Ready;
        var last = await GetLastIdAsync();

        await fixture.PauseBrokerAsync();
        try
        {
            var watch = Stopwatch.StartNew();
            Assert.Equal(HttpStatusCode.OK, await fixture.SendWebhookAsync(order.RefCode, 100_000, Guid.NewGuid().ToString("N")));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"The request took {watch.Elapsed}");
            Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(orderId)).Status);

            await WaitUntilAsync(async () => (await GetMessagesAsync(last)).Any(x => x.Attempts > 0));
            var waiting = await GetMessagesAsync(last);
            Assert.Contains(waiting, x => x.Type == typeof(OrderPaidIntegrationEvent).FullName);
            Assert.All(waiting, x => Assert.Null(x.SentAt));
        }
        finally
        {
            await fixture.UnpauseBrokerAsync();
        }

        await WaitUntilAsync(() => Task.FromResult(received.Any(x => x.OrderId == orderId)));
        await WaitUntilAsync(async () => (await GetMessagesAsync(last)).All(x => x.SentAt != null && x.Payload == null));
        Assert.Equal(order.Code, received.First(x => x.OrderId == orderId).OrderCode);
        await consumer.StopAsync();
    }

    [Fact]
    public async Task Rollback_leaves_no_message()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var last = await GetLastIdAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.ExecuteInTransactionAsync(async db =>
        {
            (await db.Users.Include(x => x.Wallet).SingleAsync(x => x.Id == user.Id)).Wallet.Deposit(5_000);
            await db.SaveChangesAsync();
            Assert.True(await db.OutboxMessages.AnyAsync(x => x.Id > last));
            throw new InvalidOperationException("Something later fails");
        }));

        Assert.Empty(await GetMessagesAsync(last));
        Assert.Equal(0, await fixture.GetBalanceAsync(user.Id));

        await fixture.FundAsync(user.Id, 5_000);
        Assert.Equal(typeof(TransactionRecordedIntegrationEvent).FullName, Assert.Single(await GetMessagesAsync(last)).Type);
    }

    [Fact]
    public async Task Message_outside_a_transaction_is_refused()
    {
        await using var scope = fixture.CreateScope();
        var eventBus = scope.ServiceProvider.GetRequiredService<IEventBus>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => eventBus.PublishAsync(new PasswordForget("a@example.test", "x")));
    }

    [Fact]
    public async Task Password_and_link_are_never_stored_or_logged_in_plain_text()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var (_, admin) = await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN);
        using var _ = admin;
        var userName = $"user{Guid.NewGuid():N}";
        var log = new RecordingLoggerProvider();
        await using var factory = new DtpWebApplicationFactory(fixture.Settings, x => x.AddSingleton<ILoggerProvider>(log));
        using var client = factory.CreateClient();
        client.BaseAddress = new Uri("https://localhost");
        client.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        var last = await GetLastIdAsync();

        Task FailAsync(object message) => message is UserCreated created && created.UserName == userName
            ? throw new HttpRequestException("RabbitMQ is down")
            : Task.CompletedTask;
        factory.Broker.OnSend = fixture.Factory.Broker.OnSend = FailAsync;
        UserCreated queued;
        try
        {
            using var response = await client.SendJsonAsync("POST", "/api/user", new
            {
                name = "New User", userName, email = $"{userName}@example.test", address = "1 Test Street",
                phoneNumber = "0912345678", roleName = ApplicationRole.MANAGER, companyId,
                confirmUrl = "https://client.test/confirm"
            });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            queued = Assert.Single(factory.PublishedMessages.OfType<UserCreated>());

            await WaitUntilAsync(() => Task.FromResult(log.Messages.Any(x => x.Contains("was not sent in attempt"))));
            var row = Assert.Single(await GetMessagesAsync(last));
            Assert.Null(row.SentAt);
            AssertNoSecret(queued, Encoding.UTF8.GetString(row.Payload!));
            AssertNoSecret(queued, Encoding.Unicode.GetString(row.Payload!));
        }
        finally
        {
            factory.Broker.OnSend = fixture.Factory.Broker.OnSend = null;
        }

        await WaitUntilAsync(async () => Assert.Single(await GetMessagesAsync(last)).SentAt is not null);
        Assert.Null(Assert.Single(await GetMessagesAsync(last)).Payload);
        await WaitUntilAsync(() => Task.FromResult(Sent(factory).Concat(Sent(fixture.Factory)).Any(queued.Equals)));
        AssertNoSecret(queued, string.Join('\n', log.Messages));

        static IEnumerable<UserCreated> Sent(DtpWebApplicationFactory host) =>
            host.Broker.Sent.Select(x => x.Message).OfType<UserCreated>();
    }

    [Fact]
    public async Task Two_instances_work_at_the_same_time_and_send_each_message_once()
    {
        const int count = 20;
        var prefix = Guid.NewGuid().ToString("N");
        await using var other = new DtpWebApplicationFactory(fixture.Settings);
        _ = other.Server;
        var hosts = new[] { fixture.Factory, other };

        // Each instance keeps its first message until the other one has another message in its hands
        var arrived = hosts.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        for (var i = 0; i < hosts.Length; i++)
        {
            var (own, others) = (arrived[i], arrived[1 - i]);
            hosts[i].Broker.OnSend = async message =>
            {
                if (message is not PasswordForget forget || !forget.Email.StartsWith(prefix)) return;
                own.TrySetResult();
                await others.Task.WaitAsync(TimeSpan.FromSeconds(8));
            };
        }

        try
        {
            await using var scope = fixture.CreateScope();
            var eventBus = scope.ServiceProvider.GetRequiredService<IEventBus>();
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(async () =>
            {
                for (var i = 0; i < count; i++) await eventBus.PublishAsync(new PasswordForget($"{prefix}{i}", "link"));
            });

            await WaitUntilAsync(() => Task.FromResult(hosts.Sum(x => GetSent(x).Count) >= count));
            // Time for a second delivery that must not happen
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
        finally
        {
            foreach (var host in hosts) host.Broker.OnSend = null;
        }

        Assert.All(hosts, x => Assert.NotEmpty(GetSent(x)));
        Assert.Equal(Enumerable.Range(0, count).Select(x => $"{prefix}{x}").Order(), hosts.SelectMany(GetSent).Order());

        List<string> GetSent(DtpWebApplicationFactory host) => host.Broker.Sent
            .Select(x => x.Message).OfType<PasswordForget>().Select(x => x.Email).Where(x => x.StartsWith(prefix)).ToList();
    }

    [Fact]
    public async Task Sent_messages_are_deleted_after_the_retention_period()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var last = await GetLastIdAsync();
        await fixture.FundAsync(user.Id, 1_000);
        await fixture.FundAsync(user.Id, 1_000);
        await WaitUntilAsync(async () => (await GetMessagesAsync(last)).All(x => x.SentAt != null));
        var (old, recent) = ((await GetMessagesAsync(last))[0].Id, (await GetMessagesAsync(last))[1].Id);
        await fixture.ExecuteDbAsync(db => db.OutboxMessages.Where(x => x.Id == old)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.SentAt, DateTime.UtcNow.AddDays(-8))));

        // Every instance cleans up when it starts, and then every hour
        await using var factory = new DtpWebApplicationFactory(fixture.Settings);
        _ = factory.Server;

        await WaitUntilAsync(async () => (await GetMessagesAsync(last)).All(x => x.Id != old));
        Assert.Contains(await GetMessagesAsync(last), x => x.Id == recent);
    }

    [Fact]
    public void Messages_survive_the_outbox_unchanged_and_only_with_the_right_key()
    {
        var serializer = CreateSerializer();
        object[] messages =
        [
            new UserCreated("Tên", "a@example.test", "user", "Pass\"word1", "Company", "https://client.test/?a=1&b=%2F"),
            new CompanyRejected("Công ty", "a@example.test", "Lý do", "https://client.test/?confirmationToken=x", new DateTime(2026, 12, 24)),
            new UserAuthenticated("Name", "user", "a@example.test"),
            new OrderPaidIntegrationEvent
            {
                OrderId = Guid.NewGuid(), OrderCode = "1", TourName = "Tour", Email = "a@example.test", FinalCost = 100_000.5m,
                TourDate = new DateTime(2026, 12, 24),
                OrderTickets = [new OrderTicketIntegrationEvent { Code = "T", Quantity = 2, GrossCost = 5, TicketKind = "Adult" }]
            },
            new OrderCanceledIntegrationEvent { OrderCode = "1", TourName = "Tour", Email = "a@example.test" },
            new WithdrawRejected { UserName = "user", Amount = 5_000, Remark = "remark", CreatedAt = DateTime.Now },
            new Withdrawn { UserName = "user", Amount = 5_000, CreatedAt = DateTime.UtcNow },
            new TransactionRecordedIntegrationEvent("a@example.test", "user", 1, 2, DateTime.Now, "code", 3, "description")
        ];

        foreach (var message in messages)
        {
            var row = serializer.Serialize(message);
            var restored = serializer.Deserialize(row);

            Assert.Equal(message.GetType(), restored.GetType());
            Assert.Equal(JsonSerializer.Serialize(message), JsonSerializer.Serialize(restored));
            Assert.ThrowsAny<CryptographicException>(() => CreateSerializer().Deserialize(row));
        }
    }

    private static OutboxSerializer CreateSerializer() => new(Options.Create(new OutboxSettings
        { EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) }));

    private static void AssertNoSecret(UserCreated message, string text)
    {
        Assert.DoesNotContain(message.DefaultPassword, text);
        Assert.DoesNotContain(TestData.GetConfirmationToken(message.ConfirmUrl), text);
        Assert.DoesNotContain(message.ConfirmUrl, text);
    }

    private Task<long> GetLastIdAsync() =>
        fixture.ExecuteDbAsync(async db => await db.OutboxMessages.MaxAsync(x => (long?)x.Id) ?? 0);

    private Task<List<OutboxMessage>> GetMessagesAsync(long afterId) => fixture.ExecuteDbAsync(db =>
        db.OutboxMessages.AsNoTracking().Where(x => x.Id > afterId).OrderBy(x => x.Id).ToListAsync());

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), "Nothing happened for 60 seconds");
            await Task.Delay(100);
        }
    }
}
