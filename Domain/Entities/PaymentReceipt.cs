namespace Domain.Entities;

/// <summary>
/// One bank transfer that PayOS reported. PayOS reports the same transfer again until it gets an answer, and one order
/// can receive several transfers, so this is what makes each of them count once.
/// </summary>
public class PaymentReceipt
{
    public Guid Id { get; private set; }

    public long OrderCode { get; private set; }

    /// <summary>The reference of the transfer at the bank.</summary>
    public string Reference { get; private set; } = null!;

    public decimal Amount { get; private set; }

    /// <summary>Null when the transfer was for a deposit.</summary>
    public Guid? BookingId { get; private set; }

    /// <summary>Null when the transfer was for a booking.</summary>
    public Guid? DepositRequestId { get; private set; }

    /// <summary>The transaction in the wallet of the customer.</summary>
    public string TransactionCode { get; private set; } = null!;

    /// <summary>True when the transfer did not pay the order and was added to the balance of the customer.</summary>
    public bool CreditedToWallet { get; private set; }

    public DateTime CreatedAt { get; private set; }

    private PaymentReceipt()
    {
    }

    public PaymentReceipt(long orderCode, string reference, decimal amount, Guid bookingId, string transactionCode,
        bool creditedToWallet, DateTimeOffset now)
    {
        OrderCode = orderCode;
        Reference = reference;
        Amount = amount;
        BookingId = bookingId;
        TransactionCode = transactionCode;
        CreditedToWallet = creditedToWallet;
        CreatedAt = now.UtcDateTime;
    }

    public static PaymentReceipt ForDeposit(long orderCode, string reference, decimal amount, Guid depositRequestId,
        string transactionCode, DateTimeOffset now) => new()
    {
        OrderCode = orderCode,
        Reference = reference,
        Amount = amount,
        DepositRequestId = depositRequestId,
        TransactionCode = transactionCode,
        CreditedToWallet = true,
        CreatedAt = now.UtcDateTime
    };
}
