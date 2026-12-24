namespace Infrastructure.Repositories.MessageBroker;

/// <summary>Wakes the <see cref="OutboxDispatcher"/> of this process, so that it does not wait for its next check.</summary>
public class OutboxSignal
{
    private readonly SemaphoreSlim _semaphore = new(0, 1);

    public void Notify()
    {
        try
        {
            _semaphore.Release();
        }
        catch (SemaphoreFullException)
        {
            // It is already awake or about to be
        }
    }

    public Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        _semaphore.WaitAsync(timeout, cancellationToken);
}
