namespace Infrastructure.Repositories.MessageBroker;

/// <summary>
/// A message for RabbitMQ that was saved together with the change it reports, and is sent afterwards by
/// <see cref="OutboxDispatcher"/>. Times are in UTC.
/// </summary>
public class OutboxMessage
{
    public const int MaxTypeLength = 200;

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

    private OutboxMessage()
    {
    }

    public OutboxMessage(Guid messageId, string type, byte[] payload, DateTime now)
    {
        MessageId = messageId;
        Type = type;
        Payload = payload;
        CreatedAt = now;
        NextAttemptAt = now;
    }

    public long Id { get; private set; }

    /// <summary>Also the id of the message in RabbitMQ, so a consumer can recognize one that was sent twice.</summary>
    public Guid MessageId { get; private set; }

    /// <summary>The full name of the CLR type.</summary>
    public string Type { get; private set; } = null!;

    /// <summary>Encrypted by <see cref="OutboxSerializer"/>, and removed once the message is sent.</summary>
    public byte[]? Payload { get; private set; }

    public DateTime CreatedAt { get; private set; }
    public DateTime NextAttemptAt { get; private set; }
    public int Attempts { get; private set; }
    public DateTime? SentAt { get; private set; }

    public void Sent(DateTime now)
    {
        Attempts++;
        SentAt = now;
        Payload = null;
    }

    /// <summary>The delay doubles with every attempt. A message is never given up.</summary>
    public void Failed(DateTime now, TimeSpan firstRetryDelay)
    {
        var delay = firstRetryDelay * Math.Pow(2, Math.Min(Attempts, 10));
        NextAttemptAt = now + (delay < MaxRetryDelay ? delay : MaxRetryDelay);
        Attempts++;
    }
}
