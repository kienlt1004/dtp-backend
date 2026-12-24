using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Application.Contracts.Payments;
using Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Net.payOS;
using Net.payOS.Types;

namespace Api.IntegrationTests.Infrastructure;

/// <summary>
/// Records payment links instead of calling PayOS. Signatures of callbacks are still checked by the real library, which
/// needs no network for it.
/// </summary>
public class RecordingPaymentGateway : IPaymentGateway
{
    public ConcurrentQueue<PaymentLinkRequest> CreatedLinks { get; } = new();
    public ConcurrentQueue<long> CancelledLinks { get; } = new();

    /// <summary>Runs before a link is created, for example to fail or to cancel the order meanwhile.</summary>
    public Func<PaymentLinkRequest, Task>? OnCreate { get; set; }

    public bool FailCancellation { get; set; }

    /// <summary>Set by the test host.</summary>
    public PayOS PayOs { get; set; } = null!;

    public async Task<PaymentLink> CreateLinkAsync(PaymentLinkRequest request)
    {
        if (OnCreate is not null) await OnCreate(request);

        CreatedLinks.Enqueue(request);
        var id = Guid.NewGuid().ToString("N");
        return new PaymentLink(id, $"https://pay.test/{id}");
    }

    public Task CancelLinkAsync(long orderCode, string reason)
    {
        CancelledLinks.Enqueue(orderCode);
        return FailCancellation ? throw new HttpRequestException("PayOS is down") : Task.CompletedTask;
    }

    public bool TryReadWebhook(WebhookType webhook, out ReceivedTransfer? transfer) =>
        new PayOsGateway(PayOs, NullLogger<PayOsGateway>.Instance).TryReadWebhook(webhook, out transfer);

    /// <summary>A callback as PayOS sends it, signed with the checksum key.</summary>
    public static object CreateWebhook(string checksumKey, long orderCode, int amount, string reference)
    {
        var data = new SortedDictionary<string, object>(StringComparer.Ordinal)
        {
            ["accountNumber"] = "12345678",
            ["amount"] = amount,
            ["code"] = "00",
            ["counterAccountBankId"] = "",
            ["counterAccountBankName"] = "",
            ["counterAccountName"] = "",
            ["counterAccountNumber"] = "",
            ["currency"] = "VND",
            ["desc"] = "success",
            ["description"] = "DTP Payment",
            ["orderCode"] = orderCode,
            ["paymentLinkId"] = "link",
            ["reference"] = reference,
            ["transactionDateTime"] = "2026-01-01 10:00:00",
            ["virtualAccountName"] = "",
            ["virtualAccountNumber"] = ""
        };
        var signed = string.Join('&', data.Select(x => $"{x.Key}={Convert.ToString(x.Value, CultureInfo.InvariantCulture)}"));
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(checksumKey), Encoding.UTF8.GetBytes(signed));

        return new
        {
            code = "00",
            desc = "success",
            success = true,
            data,
            signature = Convert.ToHexString(signature).ToLowerInvariant()
        };
    }
}
