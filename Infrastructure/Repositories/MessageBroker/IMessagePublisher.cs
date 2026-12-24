using MassTransit;

namespace Infrastructure.Repositories.MessageBroker;

/// <summary>Sends a message to the broker, and returns when the broker has it.</summary>
public interface IMessagePublisher
{
    Task PublishAsync(object message, Guid messageId, CancellationToken cancellationToken);
}

public class RabbitMqPublisher(IBus bus) : IMessagePublisher
{
    public Task PublishAsync(object message, Guid messageId, CancellationToken cancellationToken) =>
        bus.Publish(message, message.GetType(), context => context.MessageId = messageId, cancellationToken);
}
