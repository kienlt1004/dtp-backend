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
    /// together may only have gained what came in from outside minus what was withdrawn.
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
        }

        var gained = wallets.Sum(x => x.Balance) - _balances.Values.Sum();
        Assert.Equal(transactions.Sum(x => MoneyFromOutside(x.Type) * x.Amount), gained);
        Assert.Equal(transactions.Count, transactions.Select(x => x.TransactionCode).Distinct().Count());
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
