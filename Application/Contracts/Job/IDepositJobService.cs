namespace Application.Contracts.Job;

public interface IDepositJobService
{
    void ScheduleExpiration(Guid depositId, TimeSpan delay);
    Task ExpireDeposit(Guid depositId);
}
