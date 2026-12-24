using Application.Contracts.Payments;
using Application.Contracts.Persistence;
using Application.Features.Payment;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Wallet.Commands;

/// <summary>For a deposit that was not paid in time. Does nothing when it was paid or failed meanwhile.</summary>
public record ExpireDeposit(Guid Id) : IRequest;

public class ExpireDepositHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    IPaymentGateway gateway,
    ILogger<ExpireDepositHandler> logger) : IRequestHandler<ExpireDeposit>
{
    public Task Handle(ExpireDeposit request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            await unitOfWork.LockDepositAsync(request.Id, cancellationToken);
            var deposit = await context.DepositRequests.FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
            if (deposit is null || !deposit.Expire()) return;

            await context.SaveChangesAsync(cancellationToken);
            unitOfWork.AfterCommit(() => gateway.TryCancelLinkAsync(deposit.OrderCode, "Deposit has expired", logger));
        }, cancellationToken);
}
