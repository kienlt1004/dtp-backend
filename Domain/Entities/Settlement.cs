namespace Domain.Entities;

/// <summary>
/// What the company received for one finished booking. A booking has at most one, which is what keeps it from being
/// paid out twice.
/// </summary>
public class Settlement
{
    public Guid Id { get; private set; }

    public Guid BookingId { get; private set; }

    /// <summary>What the company received: the price the customer paid minus the commission.</summary>
    public decimal Amount { get; private set; }

    /// <summary>In percent.</summary>
    public double CommissionRate { get; private set; }

    public decimal CommissionAmount { get; private set; }

    /// <summary>Null when there was nothing to pay out.</summary>
    public string? TransactionCode { get; private set; }

    public DateTime CreatedAt { get; private set; }

    public virtual TourBooking Booking { get; private set; } = null!;

    private Settlement()
    {
    }

    public Settlement(Guid bookingId, decimal paidAmount, double commissionRate, DateTimeOffset now)
    {
        if (commissionRate is not (>= 0 and <= 100))
        {
            throw new ArgumentOutOfRangeException(nameof(commissionRate), commissionRate, "Must be between 0 and 100.");
        }

        BookingId = bookingId;
        CommissionRate = commissionRate;
        CommissionAmount = Money.RoundToDong(paidAmount * (decimal)commissionRate / 100m);
        Amount = paidAmount - CommissionAmount;
        CreatedAt = now.UtcDateTime;
    }

    public void PaidWith(string transactionCode) => TransactionCode = transactionCode;
}
