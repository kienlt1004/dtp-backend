namespace Domain.Enum;

public enum CompanyStatus
{
    /// <summary>Waits for a review, also after a rejected company sent its data again.</summary>
    Pending,
    /// <summary>Has a licence. This is final.</summary>
    Approved,
    Rejected,
}
