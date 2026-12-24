using System.ComponentModel.DataAnnotations;
using Application.Contracts;
using Application.Contracts.Persistence;
using Domain.Entities;
using Functional.Option;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Wallet.Commands;

public record WalletWithdraw : IRequest<Option<ExternalTransaction>>
{
    [Required]
    [Range(5000, double.MaxValue, ErrorMessage = "The amount must be at least 5,000.")]
    public decimal Amount { get; set; }
    public required string BankAccountNumber { get; set; }
    public required string BankName { get; set; }
    public required string BankAccount { get; set; }
}

public class WalletWithdrawHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    WalletLedger ledger,
    IUserContextService service) : IRequestHandler<WalletWithdraw, Option<ExternalTransaction>>
{
    public Task<Option<ExternalTransaction>> Handle(WalletWithdraw request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(() => WithdrawAsync(request, cancellationToken), cancellationToken);

    private async Task<Option<ExternalTransaction>> WithdrawAsync(WalletWithdraw request,
        CancellationToken cancellationToken)
    {
        var userId = service.GetCurrentUserId()!;

        var user = await context.Users
            .SingleOrDefaultAsync(u => u.Id == userId && u.Wallet != null, cancellationToken: cancellationToken);

        if (user is not null)
        {
            var transaction = await ledger.WithdrawAsync(userId, request.Amount, cancellationToken);
            var externalTransaction = user.RequestWithdraw(transaction.TransactionCode,
                transaction.Amount, $"Rut tien {request.Amount}",
                request.BankName, request.BankAccountNumber,request.BankAccount);
            context.ExternalTransaction.Add(externalTransaction);
            await context.SaveChangesAsync(cancellationToken);
            return externalTransaction;
        }

        return Option.None;
    }
}