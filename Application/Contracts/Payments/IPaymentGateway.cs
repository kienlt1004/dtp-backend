using Net.payOS.Types;

namespace Application.Contracts.Payments;

public record PaymentLinkItem(string Name, int Quantity, decimal Price);

public record PaymentLinkRequest(
    long OrderCode,
    decimal Amount,
    IReadOnlyList<PaymentLinkItem> Items,
    string ReturnUrl,
    string CancelUrl,
    string BuyerName,
    string BuyerEmail,
    string? BuyerPhone,
    DateTimeOffset ExpiresAt);

public record PaymentLink(string Id, string CheckoutUrl);

/// <summary>A bank transfer that arrived for an order.</summary>
/// <param name="Reference">Identifies the transfer, also when it is reported again.</param>
public record ReceivedTransfer(long OrderCode, int Amount, string Reference);

public interface IPaymentGateway
{
    Task<PaymentLink> CreateLinkAsync(PaymentLinkRequest request);

    /// <summary>After this, the customer can no longer pay the order.</summary>
    Task CancelLinkAsync(long orderCode, string reason);

    /// <summary>
    /// Checks the signature. Returns false when the message was not sent by the provider. The transfer is null when the
    /// message is genuine but does not report money.
    /// </summary>
    bool TryReadWebhook(WebhookType webhook, out ReceivedTransfer? transfer);
}
