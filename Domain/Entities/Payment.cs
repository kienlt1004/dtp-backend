using Domain.Enum;

namespace Domain.Entities;

public class Payment : AuditEntity
{
    public Guid BookingId { get; private set; }

    public PaymentMethod Method { get; private set; } = PaymentMethod.PayOs;

    public PaymentStatus Status { get; private set; }

    /// <summary>The reference of the bank transfer that paid this order. No two payments share one.</summary>
    public string? RefExternalTransactionCode { get; private set; }
    
    public decimal NetCost  { get; private set; }

    public string? RefTransactionCode { get; private set; }

    public string? PaymentLinkId { get; private set; }

    /// <summary>When the order was cancelled after it had been paid.</summary>
    public DateTime? CancelledAt { get; private set; }

    /// <summary>What the customer got back then. The platform kept the rest of <see cref="NetCost"/> as a fee.</summary>
    public decimal RefundedAmount { get; private set; }

    /// <summary>The transaction in the wallet of the platform. Null when nothing was given back.</summary>
    public string? RefundTransactionCode { get; private set; }

    public virtual TourBooking Booking { get; private set; } = null!;

    public Payment()
    {
    }

    public Payment(Guid bookingId, string? paymentLinkId, decimal netCost)
    {
        BookingId = bookingId;
        NetCost = netCost;
        Status = PaymentStatus.Pending;
        PaymentLinkId = paymentLinkId;
    }

    /// <summary>For an order that costs nothing after its discount: it is paid without PayOS and without a transaction.</summary>
    public static Payment Free(Guid bookingId) => new(bookingId, null, 0)
    {
        Method = PaymentMethod.InApp,
        Status = PaymentStatus.Completed
    };

    public void AssignLink(string paymentLinkId) => PaymentLinkId = paymentLinkId;

    public void PurchaseBooking(string transactionCode, string? externalTransactionCode = null)
    {
        if (Status != PaymentStatus.Pending)
        {
            throw new ConflictException($"Can't purchase this tour booking. Status: {Status}");
        }

        RefTransactionCode = transactionCode;
        RefExternalTransactionCode = externalTransactionCode;
        Status = PaymentStatus.Completed;

        Booking.Purchase();
    }

    /// <summary>Also for a payment that was started with PayOS.</summary>
    public void PurchaseFromWallet(string transactionCode)
    {
        PurchaseBooking(transactionCode);
        Method = PaymentMethod.InApp;
    }

    /// <summary>
    /// The paid order is cancelled. Without a refund the payment stays completed, because the money was received and kept.
    /// </summary>
    public void Refund(decimal amount, DateTimeOffset now)
    {
        if (Status != PaymentStatus.Completed || CancelledAt is not null)
        {
            throw new ConflictException($"Can't refund this tour booking. Status: {Status}");
        }

        if (amount < 0 || amount > NetCost)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "Must be between 0 and what was paid.");
        }

        CancelledAt = now.UtcDateTime;
        RefundedAmount = amount;
        if (amount > 0) Status = PaymentStatus.Refunded;
    }

    public void RefundedWith(string transactionCode) => RefundTransactionCode = transactionCode;

    public void Cancel()
    {
        if (Status != PaymentStatus.Pending)
        {
            throw new ConflictException($"Can't cancel this payment. Status: {Status}");
        }
        
        Status = PaymentStatus.Canceled;
    }

    public bool IsPending() => Status == PaymentStatus.Pending;

    public bool IsPaid()
    {
        return Status == PaymentStatus.Completed;
    }
}