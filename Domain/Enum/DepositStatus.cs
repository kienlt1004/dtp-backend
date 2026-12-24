namespace Domain.Enum;

public enum DepositStatus
{
    Pending,
    Completed,
    /// <summary>Not paid in time. Money that still arrives completes it.</summary>
    Expired,
    /// <summary>PayOS created no link.</summary>
    Failed,
}
