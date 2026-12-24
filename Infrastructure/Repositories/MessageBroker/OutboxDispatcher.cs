using System.Data;
using Infrastructure.Common.Settings;
using Infrastructure.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Repositories.MessageBroker;

/// <summary>
/// Sends the messages of the outbox. Each one is locked while it is sent, and other instances skip locked rows. When this
/// process dies after sending and before saving that, the lock is released and the message is sent again with the same id.
/// </summary>
public class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IMessagePublisher publisher,
    OutboxSerializer serializer,
    OutboxSignal signal,
    IOptions<OutboxSettings> settings,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PurgeInterval = TimeSpan.FromHours(1);

    private readonly TimeSpan _retryDelay = TimeSpan.FromSeconds(Math.Max(1, settings.Value.RetrySeconds));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextPurge = DateTime.UtcNow;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Stops at the first failure: when the broker is down, the others would fail as well
                while (await SendNextAsync(stoppingToken))
                {
                }

                if (DateTime.UtcNow >= nextPurge)
                {
                    nextPurge = DateTime.UtcNow + PurgeInterval;
                    await PurgeAsync(stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "The outbox could not be processed");
            }

            await signal.WaitAsync(_retryDelay, stoppingToken);
        }
    }

    /// <summary>Returns false when nothing is due or the message could not be sent.</summary>
    private async Task<bool> SendNextAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<DtpDbContext>();
        await using var transaction =
            await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        var message = (await context.OutboxMessages.FromSqlInterpolated(
            $"""
             SELECT * FROM `OutboxMessages` WHERE `SentAt` IS NULL AND `NextAttemptAt` <= {DateTime.UtcNow}
             ORDER BY `NextAttemptAt`, `Id` LIMIT 1 FOR UPDATE SKIP LOCKED
             """).ToListAsync(cancellationToken)).SingleOrDefault();
        if (message is null) return false;

        try
        {
            // Without a limit, publishing waits until the broker is back
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(PublishTimeout);
            await publisher.PublishAsync(serializer.Deserialize(message), message.MessageId, timeout.Token);
            message.Sent(DateTime.UtcNow);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            message.Failed(DateTime.UtcNow, _retryDelay);
            // Never the payload, it can contain a password
            logger.LogError(ex, "Message {MessageId} of type {Type} was not sent in attempt {Attempt}, next attempt at {NextAttemptAt:O}",
                message.MessageId, message.Type, message.Attempts, message.NextAttemptAt);
        }

        // Not cancelled any more, because the message may be sent already
        await context.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
        return message.SentAt is not null;
    }

    private async Task PurgeAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<DtpDbContext>();
        var sentBefore = DateTime.UtcNow.AddDays(-settings.Value.RetentionDays);
        await context.OutboxMessages.Where(x => x.SentAt < sentBefore).ExecuteDeleteAsync(cancellationToken);
    }
}
