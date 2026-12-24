using Application.Contracts.Persistence;
using Application.Features.Order.Commands;
using Application.Features.Wallet.Commands;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Payment.Commands;

/// <summary>
/// A transfer that PayOS reported. What it is for is decided only by what was saved with its order code before the link
/// was created. <see cref="PayOrder"/> also handles codes that nobody knows.
/// </summary>
public record ReceiveTransfer(long OrderCode, int Amount, string Reference) : IRequest;

public class ReceiveTransferHandler(IDtpDbContext context, IMediator mediator) : IRequestHandler<ReceiveTransfer>
{
    public async Task Handle(ReceiveTransfer request, CancellationToken cancellationToken)
    {
        var isDeposit = await context.DepositRequests.AnyAsync(x => x.OrderCode == request.OrderCode, cancellationToken);
        if (isDeposit)
        {
            await mediator.Send(new CreditDeposit(request.OrderCode, request.Amount, request.Reference), cancellationToken);
        }
        else
        {
            await mediator.Send(new PayOrder(request.OrderCode, request.Amount, request.Reference), cancellationToken);
        }
    }
}
