using Domain.Enum;

namespace Domain.Entities;

/// <summary>
/// A user wants to put money into the wallet through PayOS. The status is only information: whatever arrives with this
/// order code is added to the balance, also when it is late, repeated by the user or another amount.
/// </summary>
public class DepositRequest : AuditEntity
{
    // Saved together with this deposit, see OrderCode
    private OrderCode? _allocatedCode;

    public string UserId { get; private set; } = null!;

    public long OrderCode { get; private set; }

    /// <summary>What the user asked for.</summary>
    public decimal Amount { get; private set; }

    /// <summary>What really arrived and was added to the balance, in all transfers together.</summary>
    public decimal ReceivedAmount { get; private set; }

    public DepositStatus Status { get; private set; }

    public string? PaymentLinkId { get; private set; }

    public string? CheckoutUrl { get; private set; }

    public DateTime ExpiresAt { get; private set; }

    private DepositRequest()
    {
    }

    public DepositRequest(string userId, OrderCode code, decimal amount, DateTimeOffset expiresAt)
    {
        UserId = userId;
        _allocatedCode = code;
        OrderCode = code.Code;
        Amount = amount;
        Status = DepositStatus.Pending;
        ExpiresAt = expiresAt.UtcDateTime;
    }

    public void AssignLink(string paymentLinkId, string checkoutUrl)
    {
        if (Status != DepositStatus.Pending)
        {
            throw new ConflictException($"Can't pay this deposit any more. Status: {Status}");
        }

        PaymentLinkId = paymentLinkId;
        CheckoutUrl = checkoutUrl;
    }

    public void Fail()
    {
        if (Status == DepositStatus.Pending) Status = DepositStatus.Failed;
    }

    /// <summary>Returns false when it was paid or failed meanwhile.</summary>
    public bool Expire()
    {
        if (Status != DepositStatus.Pending) return false;

        Status = DepositStatus.Expired;
        return true;
    }

    public void Receive(decimal amount)
    {
        ReceivedAmount += amount;
        Status = DepositStatus.Completed;
    }

    /// <summary>Does not depend on the job that expires deposits.</summary>
    public DepositStatus GetStatus(DateTimeOffset now) =>
        Status == DepositStatus.Pending && ExpiresAt <= now.UtcDateTime ? DepositStatus.Expired : Status;
}
