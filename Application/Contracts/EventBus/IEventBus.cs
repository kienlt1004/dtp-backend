namespace Application.Contracts.EventBus;

public interface IEventBus
{
    /// <summary>
    /// Saves the message in the current transaction, see <see cref="Persistence.IUnitOfWork"/>, and fails without one. It is
    /// sent after the commit and never after a rollback. Consumers can get it more than once, and not always in order.
    /// </summary>
    Task PublishAsync<T>(T message, CancellationToken cancellationToken = default) where T : class;
}
