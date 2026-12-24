using Application.Contracts.EventBus;
using Application.Contracts.Persistence;
using Infrastructure.Contexts;

namespace Infrastructure.Repositories.MessageBroker;

/// <summary>Only adds the message to the outbox of the current transaction. <see cref="OutboxDispatcher"/> sends it.</summary>
public class EventBus(DtpDbContext context, IUnitOfWork unitOfWork, OutboxSerializer serializer, OutboxSignal signal)
    : IEventBus
{
    public Task PublishAsync<T>(T message, CancellationToken cancellationToken = default) where T : class
    {
        unitOfWork.AfterCommit(() =>
        {
            signal.Notify();
            return Task.CompletedTask;
        });
        context.OutboxMessages.Add(serializer.Serialize(message));
        return Task.CompletedTask;
    }
}
