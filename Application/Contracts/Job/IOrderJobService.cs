namespace Application.Contracts.Job;

public interface IOrderJobService
{
    /// <summary>Returns the id of the job, for <see cref="PaidCheck"/>.</summary>
    string ScheduleCancelOrder(Guid bookingId);
    Task CancelOrder(Guid bookingId);
    /// <summary>Removes the cancellation job of a paid order. If that fails, the job does nothing when it runs.</summary>
    void PaidCheck(string? jobId);
    /// <summary>Settles every finished booking.</summary>
    Task MarkToursAsCompleted();
}