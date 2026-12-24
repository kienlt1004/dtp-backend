using System.Text.Json.Serialization;
using Application.Contracts.EventBus;
using Application.Contracts.Persistence;
using Application.Messaging.Wallet;
using Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Wallet.Commands;

public record RejectExternalTransaction : IRequest
{
    public string Remark { get; set; }
    
    [JsonIgnore]
    public Guid Id { get; set; }
}

public class RejectExternalTransactionHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    WalletLedger ledger,
    IEventBus eventBus,
    ILogger<AcceptExternalTransactionHandler> logger
    ) : IRequestHandler<RejectExternalTransaction>
{
    public Task Handle(RejectExternalTransaction request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            await unitOfWork.LockExternalTransactionAsync(request.Id, cancellationToken);
            var externalTransaction = await context.ExternalTransaction
                .Include(x => x.User)
                .FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                ?? throw new NotFoundException("Withdrawal not found");

            externalTransaction.RejectWithdrawal();
            await ledger.ReturnWithdrawalAsync(externalTransaction.UserId, externalTransaction.Amount,
                $"Yêu cầu rút tiền {externalTransaction.ExternalTransactionCode} bị từ chối", cancellationToken);

            await eventBus.PublishAsync(new WithdrawRejected
            {
                Amount = externalTransaction.Amount,
                Description = externalTransaction.Description,
                ExternalTransactionCode = externalTransaction.ExternalTransactionCode,
                TransactionCode = externalTransaction.TransactionCode,
                Email = externalTransaction.User.Email,
                UserName = externalTransaction.User.UserName,
                CreatedAt = VietnamTime.FromUtc(externalTransaction.CreatedAt),
                Remark = request.Remark
            }, cancellationToken);
            logger.LogInformation("Queued WithdrawRejected for withdrawal {ExternalTransactionId}", request.Id);
        }, cancellationToken);
}