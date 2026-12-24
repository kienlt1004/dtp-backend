using System.Text.Json.Serialization;
using Application.Contracts.EventBus;
using Application.Contracts.Persistence;
using Application.Messaging.Wallet;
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
                .FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
            if (externalTransaction is null) return;

            externalTransaction.RejectWithdrawal();
            await ledger.ReturnWithdrawalAsync(externalTransaction.UserId, externalTransaction.Amount,
                $"Yêu cầu rút tiền {externalTransaction.ExternalTransactionCode} bị từ chối", cancellationToken);

            unitOfWork.AfterCommit(async () =>
            {
                await eventBus.PublishAsync(new WithdrawRejected
                {
                    Amount = externalTransaction.Amount,
                    Description = externalTransaction.Description,
                    ExternalTransactionCode = externalTransaction.ExternalTransactionCode,
                    TransactionCode = externalTransaction.TransactionCode,
                    Email = externalTransaction.User.Email,
                    UserName = externalTransaction.User.UserName,
                    CreatedAt = externalTransaction.CreatedAt,
                    Remark = request.Remark
                }, cancellationToken);
                logger.LogInformation($"Publish RejectExternalTransaction {nameof(WithdrawRejected)} paid {request.Id}");
            });
        }, cancellationToken);
}