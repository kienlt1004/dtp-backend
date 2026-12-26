using System.Text.Json.Serialization;
using Domain.Enum;

namespace Domain.Entities;

public partial class Company : AuditEntity
{
    public string Name { get; set; } = null!;

    public string Email { get; set; } = null!;

    public string Phone { get; set; } = null!;
    public string Address { get; set; } = null!;

    public string TaxCode { get; set; } = null!;
    
    /// <summary>In percent, like every commission rate.</summary>
    public const double DefaultCommissionRate = 10;

    public double CommissionRate { get; set; } = DefaultCommissionRate;

    public const int MaxRejectionReasonLength = 500;

    /// <summary>How long a rejected company can use the link to send its data again.</summary>
    public static readonly TimeSpan ResubmissionLifetime = TimeSpan.FromDays(14);

    public CompanyStatus Status { get; private set; }

    /// <summary>Not stored. <see cref="Status"/> is the only record, so the two cannot disagree. Queries need the status.</summary>
    public bool Licensed => Status == CompanyStatus.Approved;

    /// <summary>
    /// Of the last review. A company that sent its data again keeps it, so that the next review can compare. An approval
    /// clears it.
    /// </summary>
    public string? RejectionReason { get; private set; }

    /// <summary>In UTC. Null when there was no review, or when it was before the reviews were recorded.</summary>
    public DateTime? ReviewedAt { get; private set; }

    /// <summary>The id of the admin.</summary>
    public string? ReviewedBy { get; private set; }

    /// <summary>Only the hash of the secret in the rejection email. Never part of an answer.</summary>
    [JsonIgnore]
    public string? ResubmissionTokenHash { get; private set; }

    [JsonIgnore]
    public DateTime? ResubmissionExpiresAt { get; private set; }

    public virtual ICollection<Tour> Tours { get; set; } = new List<Tour>();
    public virtual ICollection<User> Staffs { get; set; } = new List<User>();

    private Company()
    {
    }

    public Company(string name, string email, string phone, string taxCode, string address, double commissionRate)
    {
        Name = name;
        Email = email;
        Phone = phone;
        TaxCode = taxCode;
        Address = address;
        CommissionRate = commissionRate;
    }

    public void AcceptLicense(string? reviewerId, DateTimeOffset now)
    {
        if (Status == CompanyStatus.Approved) throw new ConflictException("Company is already approved");

        Review(CompanyStatus.Approved, null, reviewerId, now);
    }

    /// <summary>
    /// A company that is already rejected can be rejected again: it then gets another link, and the old one stops working.
    /// That is also the way out when the link was lost or has expired.
    /// </summary>
    public void Reject(string reason, string? reviewerId, DateTimeOffset now, string resubmissionTokenHash,
        DateTimeOffset resubmissionExpiresAt)
    {
        // It has an account and maybe bookings, which a rejection would leave behind
        if (Status == CompanyStatus.Approved) throw new ConflictException("Company is already approved");

        Review(CompanyStatus.Rejected, reason, reviewerId, now);
        ResubmissionTokenHash = resubmissionTokenHash;
        ResubmissionExpiresAt = resubmissionExpiresAt.UtcDateTime;
    }

    private void Review(CompanyStatus status, string? reason, string? reviewerId, DateTimeOffset now)
    {
        Status = status;
        RejectionReason = reason;
        ReviewedAt = now.UtcDateTime;
        ReviewedBy = reviewerId;
        ClearResubmission();
    }

    public bool CanResubmitWith(string tokenHash, DateTimeOffset now) =>
        Status == CompanyStatus.Rejected && ResubmissionTokenHash == tokenHash && ResubmissionExpiresAt > now.UtcDateTime;

    /// <summary>The caller has checked the link with <see cref="CanResubmitWith"/>. The commission stays the same.</summary>
    public void Resubmit(string name, string email, string phone, string address, string taxCode)
    {
        UpdateDetails(name, email, phone, address, taxCode, CommissionRate);
        Status = CompanyStatus.Pending;
        ClearResubmission();
    }

    private void ClearResubmission()
    {
        ResubmissionTokenHash = null;
        ResubmissionExpiresAt = null;
    }

    public void Delete() => IsDeleted = true;

    public void UpdateDetails(string name, string email, string phone, string address, string taxCode, double commissionRate)
    {
        Name = name;
        Email = email;
        Phone = phone;
        Address = address;
        TaxCode = taxCode;
        CommissionRate = commissionRate;
    }

    public void AddStaff(User staff) => Staffs.Add(staff);
}