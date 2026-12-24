using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests.Infrastructure;

/// <summary>
/// The wallets at one moment. Tests share the database, and the seeded wallets start with money that no transaction
/// explains, so only what happened after that moment is checked.
/// </summary>
public class MoneySnapshot
{
    private readonly Dictionary<Guid, decimal> _balances;
    private readonly HashSet<Guid> _transactions;

    private MoneySnapshot(Dictionary<Guid, decimal> balances, HashSet<Guid> transactions)
    {
        _balances = balances;
        _transactions = transactions;
    }

    public static Task<MoneySnapshot> TakeAsync(ApiFixture fixture) => fixture.ExecuteDbAsync(async db => new MoneySnapshot(
        await db.Wallets.ToDictionaryAsync(x => x.Id, x => x.Balance),
        (await db.Transactions.Select(x => x.Id).ToListAsync()).ToHashSet()));

    /// <summary>
    /// Every balance has to be explained by the transactions of that wallet, no wallet may be negative, and all wallets
    /// together may only have gained what came in from outside minus what was withdrawn. Every reported transfer has one
    /// transaction, a deposit has received exactly what its transfers add up to, and a payment knows what was refunded.
    /// </summary>
    public Task AssertBalancedAsync(ApiFixture fixture) => fixture.ExecuteDbAsync(async db =>
    {
        var wallets = await db.Wallets.AsNoTracking().ToListAsync();
        var transactions = (await db.Transactions.AsNoTracking().ToListAsync())
            .Where(x => !_transactions.Contains(x.Id))
            .ToList();

        foreach (var wallet in wallets)
        {
            var own = transactions.Where(x => x.WalletId == wallet.Id).ToList();
            var expected = _balances.GetValueOrDefault(wallet.Id) + own.Sum(x => EffectOnWallet(x.Type) * x.Amount);

            Assert.True(expected == wallet.Balance,
                $"Wallet {wallet.Id} has {wallet.Balance}, but its transactions add up to {expected}");
            Assert.True(wallet.Balance >= 0, $"Wallet {wallet.Id} is negative: {wallet.Balance}");
            if (own.Count > 0) Assert.Contains(own, x => x.AfterTransactionBalance == wallet.Balance);

            // Each transaction starts with the balance that the one before it left. Their order is not stored exactly
            Assert.Equal(
                own.Select(x => x.AfterTransactionBalance).Append(_balances.GetValueOrDefault(wallet.Id)).Order(),
                own.Select(x => x.AfterTransactionBalance - EffectOnWallet(x.Type) * x.Amount).Append(wallet.Balance).Order());
        }

        var gained = wallets.Sum(x => x.Balance) - _balances.Values.Sum();
        Assert.Equal(transactions.Sum(x => MoneyFromOutside(x.Type) * x.Amount), gained);
        Assert.Equal(transactions.Count, transactions.Select(x => x.TransactionCode).Distinct().Count());

        var receipts = await db.PaymentReceipts.AsNoTracking().ToListAsync();
        foreach (var receipt in receipts)
        {
            Assert.True(receipt.BookingId is null != receipt.DepositRequestId is null);
            var transaction = await db.Transactions.AsNoTracking().SingleAsync(x => x.TransactionCode == receipt.TransactionCode);
            Assert.Equal((receipt.Amount, receipt.CreditedToWallet ? TransactionType.Deposit : TransactionType.ThirdPartyPayment),
                (transaction.Amount, transaction.Type));
        }

        Assert.Equal(receipts.Count, receipts.Select(x => x.TransactionCode).Distinct().Count());
        foreach (var deposit in await db.DepositRequests.AsNoTracking().ToListAsync())
        {
            Assert.Equal(receipts.Where(x => x.DepositRequestId == deposit.Id).Sum(x => x.Amount), deposit.ReceivedAmount);
        }

        foreach (var payment in await db.Payments.AsNoTracking().ToListAsync())
        {
            Assert.Equal(payment.Status == PaymentStatus.Refunded, payment.RefundedAmount > 0);
            Assert.Equal(payment.Status == PaymentStatus.Refunded, payment.RefundTransactionCode is not null);
            if (payment.RefundTransactionCode is null) continue;

            Assert.NotNull(payment.CancelledAt);
            var transaction = await db.Transactions.AsNoTracking().SingleAsync(x => x.TransactionCode == payment.RefundTransactionCode);
            Assert.Equal((payment.RefundedAmount, TransactionType.Transfer), (transaction.Amount, transaction.Type));
        }
    });

    private static int EffectOnWallet(TransactionType type) => type switch
    {
        TransactionType.Deposit or TransactionType.Receive or TransactionType.Refund
            or TransactionType.RefundWithdrawRequest => 1,
        TransactionType.Withdraw or TransactionType.Transfer or TransactionType.Payment => -1,
        // Shown in the wallet of the customer, but the money goes straight to the platform
        TransactionType.ThirdPartyPayment => 0,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null)
    };

    private static int MoneyFromOutside(TransactionType type) => type switch
    {
        TransactionType.Deposit or TransactionType.ThirdPartyPayment or TransactionType.RefundWithdrawRequest => 1,
        TransactionType.Withdraw => -1,
        _ => 0
    };
}
