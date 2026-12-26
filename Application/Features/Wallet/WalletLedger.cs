using Application.Contracts.Persistence;
using Domain.Common;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WalletEntity = Domain.Entities.Wallet;

namespace Application.Features.Wallet;

public record Refund(string UserId, decimal Amount, string OrderCode);

/// <summary>
/// The only place that changes balances. Each method locks all wallets it needs at once, works with the balances read
/// under that lock and saves. The caller provides the transaction, see <see cref="IUnitOfWork.ExecuteAsync"/>.
/// </summary>
public class WalletLedger(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    IUserRepository userRepository,
    ILogger<WalletLedger> logger)
{
    /// <summary>The customer paid an order from outside, and the money goes to the pool of the platform.</summary>
    /// <returns>The code of the transaction in the wallet of the customer.</returns>
    public async Task<string> ReceivePaymentAsync(string userId, decimal amount, string description,
        CancellationToken cancellationToken)
    {
        var poolId = await userRepository.GetPoolWalletIdAsync();
        var walletId = await GetWalletIdAsync(userId, cancellationToken);
        var wallets = await unitOfWork.LockWalletsAsync([poolId, walletId], cancellationToken);

        var transactionCode = wallets[walletId].ThirdPartyPay(wallets[poolId], amount, description);
        await context.SaveChangesAsync(cancellationToken);
        return transactionCode;
    }

    /// <summary>
    /// The customer pays an order with the balance, and the money goes to the pool of the platform. Not from the pool
    /// itself: nothing would come in, but the company would be paid for the order.
    /// </summary>
    /// <returns>The code of the transaction in the wallet of the customer.</returns>
    public async Task<string> PayInAppAsync(string userId, decimal amount, string description,
        CancellationToken cancellationToken)
    {
        var poolId = await userRepository.GetPoolWalletIdAsync();
        var walletId = await GetWalletIdAsync(userId, cancellationToken);
        EnsureNotPool(walletId, poolId, "pay an order");
        var wallets = await unitOfWork.LockWalletsAsync([poolId, walletId], cancellationToken);

        var transactionCode = wallets[walletId].PayInApp(wallets[poolId], amount, description);
        await context.SaveChangesAsync(cancellationToken);
        return transactionCode;
    }

    /// <summary>Makes everyone else who needs the wallet of the user wait until the end of the transaction.</summary>
    public Task HoldAsync(string userId, CancellationToken cancellationToken) => LockAsync(userId, cancellationToken);

    /// <summary>Money that came from outside and belongs to the user.</summary>
    public async Task<string> DepositAsync(string userId, decimal amount, string description,
        CancellationToken cancellationToken)
    {
        var walletId = await GetWalletIdAsync(userId, cancellationToken);
        var wallets = await unitOfWork.LockWalletsAsync([walletId], cancellationToken);

        var transaction = wallets[walletId].Deposit(amount, description);
        await context.SaveChangesAsync(cancellationToken);
        return transaction.TransactionCode;
    }

    /// <summary>Pays all refunds from the pool, or none and throws when the pool cannot cover them.</summary>
    /// <returns>The code of the transaction in the wallet of the platform for each refund, in the same order.</returns>
    public async Task<IReadOnlyList<string>> RefundAsync(IReadOnlyCollection<Refund> refunds,
        CancellationToken cancellationToken)
    {
        if (refunds.Count == 0) return [];

        var poolId = await userRepository.GetPoolWalletIdAsync();
        var userIds = refunds.Select(x => x.UserId).Distinct().ToList();
        var walletIds = await context.Wallets
            .Where(x => userIds.Contains(x.UserId))
            .Select(x => new { x.UserId, x.Id })
            .ToDictionaryAsync(x => x.UserId, x => x.Id, cancellationToken);
        var wallets = await unitOfWork.LockWalletsAsync(walletIds.Values.Append(poolId), cancellationToken);

        var pool = wallets[poolId];
        var total = refunds.Sum(x => x.Amount);
        if (pool.Balance < total)
        {
            // The customer sees this message, so it does not mention the balance of the platform
            logger.LogError("The pool has {Balance}, not enough to refund {Total}", pool.Balance, total);
            throw new ConflictException("The refund can't be paid at the moment. Nothing was cancelled, please try again later.");
        }

        var transactionCodes = refunds
            .Select(refund => pool.Refund(wallets[walletIds[refund.UserId]], refund.Amount,
                $"Refunded {refund.Amount:0} for TourBooking Code: {refund.OrderCode}"))
            .ToList();

        await context.SaveChangesAsync(cancellationToken);
        return transactionCodes;
    }

    /// <summary>Pays a company from the pool. Returns null, and changes nothing, when the pool cannot cover it.</summary>
    public async Task<string?> PayOutAsync(Guid receiverWalletId, decimal amount, string description,
        CancellationToken cancellationToken)
    {
        var poolId = await userRepository.GetPoolWalletIdAsync();
        var wallets = await unitOfWork.LockWalletsAsync([poolId, receiverWalletId], cancellationToken);
        if (wallets[poolId].Balance < amount) return null;

        var transactionCode = wallets[poolId].Transfer(wallets[receiverWalletId], amount, description);
        await context.SaveChangesAsync(cancellationToken);
        return transactionCode;
    }

    /// <summary>Not from the pool: its money belongs to customers and companies.</summary>
    public async Task<Transaction> WithdrawAsync(string userId, decimal amount, CancellationToken cancellationToken)
    {
        var poolId = await userRepository.GetPoolWalletIdAsync();
        EnsureNotPool(await GetWalletIdAsync(userId, cancellationToken), poolId, "be withdrawn");

        var wallet = await LockAsync(userId, cancellationToken);
        var transaction = wallet.Withdraw(amount);
        await context.SaveChangesAsync(cancellationToken);
        return transaction;
    }

    public async Task ReturnWithdrawalAsync(string userId, decimal amount, string description,
        CancellationToken cancellationToken)
    {
        var wallet = await LockAsync(userId, cancellationToken);
        wallet.RefundRequest(amount, description);
        await context.SaveChangesAsync(cancellationToken);
    }

    private static void EnsureNotPool(Guid walletId, Guid poolId, string action)
    {
        if (walletId == poolId)
        {
            throw new ForbiddenException(
                $"The money in the wallet of the platform belongs to customers and companies and can't {action}.");
        }
    }

    private async Task<WalletEntity> LockAsync(string userId, CancellationToken cancellationToken)
    {
        var walletId = await GetWalletIdAsync(userId, cancellationToken);
        return (await unitOfWork.LockWalletsAsync([walletId], cancellationToken))[walletId];
    }

    private Task<Guid> GetWalletIdAsync(string userId, CancellationToken cancellationToken) =>
        context.Wallets.Where(x => x.UserId == userId).Select(x => x.Id).SingleAsync(cancellationToken);
}
