namespace Application.Contracts.Job;

public interface IOrderJobService
{
    void ScheduleCancelOrder(Guid bookingId);
    Task CancelOrder(Guid bookingId);
    /// <summary>Removes the cancellation job of a paid order. Without a job there is nothing to do.</summary>
    void PaidCheck(string? jobId);
    /// <summary>Settles every finished booking.</summary>
    Task MarkToursAsCompleted();
}