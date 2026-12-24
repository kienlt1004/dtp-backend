using System.Globalization;
using Application.Contracts.Firebase;
using Application.Contracts.Persistence;
using Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Wallet.Commands;

public record CreditDeposit(long OrderCode, int Amount, string Reference) : IRequest;

/// <summary>
/// Adds a transfer that PayOS reported for a deposit to the balance, once for each reference. The status and the
/// requested amount do not matter, because the money has arrived.
/// </summary>
public class CreditDepositHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    WalletLedger ledger,
    IFcmService fcmService,
    TimeProvider clock,
    ILogger<CreditDepositHandler> logger) : IRequestHandler<CreditDeposit>
{
    public Task Handle(CreditDeposit request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(() => ReceiveAsync(request, cancellationToken), cancellationToken);

    private async Task ReceiveAsync(CreditDeposit request, CancellationToken cancellationToken)
    {
        if (request.Amount <= 0)
        {
            // Sending it again would not help
            logger.LogWarning("PayOS reported {Amount} for deposit {OrderCode}, which is ignored", request.Amount, request.OrderCode);
            return;
        }

        var depositId = await context.DepositRequests
            .Where(x => x.OrderCode == request.OrderCode)
            .Select(x => x.Id)
            .SingleAsync(cancellationToken);
        await unitOfWork.LockDepositAsync(depositId, cancellationToken);

        var isKnown = await context.PaymentReceipts.AnyAsync(
            x => x.OrderCode == request.OrderCode && x.Reference == request.Reference, cancellationToken);
        if (isKnown) return;

        var deposit = await context.DepositRequests.SingleAsync(x => x.Id == depositId, cancellationToken);
        if (deposit.ReceivedAmount > 0 || deposit.Amount != request.Amount)
        {
            logger.LogWarning(
                "PayOS reported {Amount} with reference {Reference} for deposit {OrderCode}, which is {Status}, expects {Expected} and has {Received}",
                request.Amount, request.Reference, request.OrderCode, deposit.Status, deposit.Amount, deposit.ReceivedAmount);
        }

        var transactionCode = await ledger.DepositAsync(deposit.UserId, request.Amount,
            $"Nạp tiền vào ví, mã nạp {request.OrderCode}", cancellationToken);
        deposit.Receive(request.Amount);
        context.PaymentReceipts.Add(PaymentReceipt.ForDeposit(request.OrderCode, request.Reference, request.Amount,
            deposit.Id, transactionCode, clock.GetUtcNow()));
        await context.SaveChangesAsync(cancellationToken);

        var amount = request.Amount.ToString("N0", CultureInfo.InvariantCulture);
        unitOfWork.AfterCommit(() => fcmService.SendToUserAsync(deposit.UserId, "Nạp tiền thành công",
            $"Ví của bạn đã được cộng {amount} VND, mã nạp {request.OrderCode}."));
    }
}
