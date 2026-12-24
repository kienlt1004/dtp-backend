using Application.Contracts.Payments;
using Microsoft.Extensions.Logging;
using Net.payOS;
using Net.payOS.Types;

namespace Infrastructure.Services;

public class PayOsGateway(PayOS payOs, ILogger<PayOsGateway> logger) : IPaymentGateway
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public async Task<PaymentLink> CreateLinkAsync(PaymentLinkRequest request)
    {
        var paymentData = new PaymentData(
            request.OrderCode,
            (int)request.Amount,
            "DTP Payment",
            request.Items.Select(x => new ItemData(x.Name, x.Quantity, (int)x.Price)).ToList(),
            request.CancelUrl,
            request.ReturnUrl,
            null,
            request.BuyerName,
            request.BuyerEmail,
            request.BuyerPhone,
            null,
            request.ExpiresAt.ToUnixTimeSeconds()
        );

        var link = await payOs.createPaymentLink(paymentData).WaitAsync(Timeout);
        return new PaymentLink(link.paymentLinkId, link.checkoutUrl);
    }

    public Task CancelLinkAsync(long orderCode, string reason) =>
        payOs.cancelPaymentLink(orderCode, reason).WaitAsync(Timeout);

    public bool TryReadWebhook(WebhookType webhook, out ReceivedTransfer? transfer)
    {
        transfer = null;
        WebhookData data;
        try
        {
            data = payOs.verifyPaymentWebhookData(webhook);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Rejected a payment callback that PayOS did not sign");
            return false;
        }

        if (webhook.success)
        {
            // Without a reference, the time of the transfer still tells a repeated message from a second transfer. With the
            // order code, because transfers for two orders can arrive in the same second
            var reference = string.IsNullOrWhiteSpace(data.reference) ? $"{data.orderCode} at {data.transactionDateTime}" : data.reference;
            transfer = new ReceivedTransfer(data.orderCode, data.amount, reference);
        }

        return true;
    }
}
