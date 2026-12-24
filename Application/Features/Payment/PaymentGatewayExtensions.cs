using Application.Contracts.Payments;
using Microsoft.Extensions.Logging;

namespace Application.Features.Payment;

public static class PaymentGatewayExtensions
{
    /// <summary>Best effort. Money that still arrives through the link goes to the wallet of the customer.</summary>
    public static async Task TryCancelLinkAsync(this IPaymentGateway gateway, long orderCode, string reason, ILogger logger)
    {
        try
        {
            await gateway.CancelLinkAsync(orderCode, reason);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The payment link of order {OrderCode} could not be cancelled", orderCode);
        }
    }
}
