using Application.Contracts.EventBus;
using Application.Contracts.Persistence;
using Application.Messaging.Wallet;
using Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Wallet.Commands;

public record AcceptExternalTransaction(Guid Id) : IRequest;

public class AcceptExternalTransactionHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    IEventBus eventBus,
    ILogger<AcceptExternalTransactionHandler> logger
) : IRequestHandler<AcceptExternalTransaction>
{
    public Task Handle(AcceptExternalTransaction request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            await unitOfWork.LockExternalTransactionAsync(request.Id, cancellationToken);
            var externalTransaction = await context.ExternalTransaction
                .Include(x => x.User)
                .FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
            if (externalTransaction is null) return;

            externalTransaction.AcceptWithdrawal();
            await context.SaveChangesAsync(cancellationToken);

            unitOfWork.AfterCommit(async () =>
            {
                await eventBus.PublishAsync(new Withdrawn
                {
                    Amount = externalTransaction.Amount,
                    Description = externalTransaction.Description,
                    ExternalTransactionCode = externalTransaction.ExternalTransactionCode,
                    TransactionCode = externalTransaction.TransactionCode,
                    Email = externalTransaction.User.Email,
                    UserName = externalTransaction.User.UserName,
                    CreatedAt = externalTransaction.CreatedAt,
                }, cancellationToken);
                logger.LogInformation($"Publish AcceptExternalTransaction {nameof(Withdrawn)} paid {request.Id}");
            });
        }, cancellationToken);
}
