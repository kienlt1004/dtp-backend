using Application.Contracts.EventBus;
using Application.Contracts.Persistence;
using Application.Messaging.Wallet;
using Domain.Common;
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
                .FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                ?? throw new NotFoundException("Withdrawal not found");

            externalTransaction.AcceptWithdrawal();
            await context.SaveChangesAsync(cancellationToken);

            await eventBus.PublishAsync(new Withdrawn
            {
                Amount = externalTransaction.Amount,
                Description = externalTransaction.Description,
                ExternalTransactionCode = externalTransaction.ExternalTransactionCode,
                TransactionCode = externalTransaction.TransactionCode,
                Email = externalTransaction.User.Email,
                UserName = externalTransaction.User.UserName,
                CreatedAt = VietnamTime.FromUtc(externalTransaction.CreatedAt),
            }, cancellationToken);
            logger.LogInformation("Queued Withdrawn for withdrawal {ExternalTransactionId}", request.Id);
        }, cancellationToken);
}
