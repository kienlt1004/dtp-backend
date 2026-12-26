using Domain.Entities;

namespace Application.Contracts.Persistence;

/// <summary>
/// The transaction of the current request or job, and the row locks taken in it.
/// <para>
/// <b>Lock order.</b> Two requests that lock the same rows in a different order block each other, so everything locks in
/// this order and skips what it does not need: companies, schedule tickets, voucher, bookings, payments, external transactions,
/// deposits, wallets, basket. Rows of one kind are locked in the order of their ids, which the methods below take care of.
/// Wallets are only locked by <c>WalletLedger</c>.
/// </para>
/// <para>
/// <b>Reading.</b> Transactions use READ COMMITTED: a query sees everything that was committed before it started. So first
/// take the lock, then read what decides. With the MySQL default, REPEATABLE READ, a query after the lock could still
/// return what was true at the start of the transaction. Entities that are already tracked are refreshed by the lock.
/// </para>
/// </summary>
public interface IUnitOfWork
{
    /// <summary>
    /// Runs the work inside the current transaction. Without one, it runs in a transaction of its own that is repeated a
    /// few times after a deadlock, so the work must not do anything outside the database except in
    /// <see cref="AfterCommit"/>.
    /// </summary>
    Task<T> ExecuteAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken = default);

    Task ExecuteAsync(Func<Task> work, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs after the commit, and never after a rollback. A failure is only logged, because the change is already saved.
    /// </summary>
    void AfterCommit(Func<Task> action);

    /// <summary>Also locks a deleted company.</summary>
    Task LockCompanyAsync(Guid companyId, CancellationToken cancellationToken = default);

    Task LockScheduleTicketsAsync(IEnumerable<Guid> scheduleIds, CancellationToken cancellationToken = default);

    Task LockVoucherAsync(Guid voucherId, CancellationToken cancellationToken = default);

    Task LockBookingsAsync(IEnumerable<Guid> bookingIds, CancellationToken cancellationToken = default);

    Task LockPaymentsAsync(IEnumerable<Guid> bookingIds, CancellationToken cancellationToken = default);

    Task LockExternalTransactionAsync(Guid externalTransactionId, CancellationToken cancellationToken = default);

    Task LockDepositAsync(Guid depositId, CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<Guid, Wallet>> LockWalletsAsync(IEnumerable<Guid> walletIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Everything that changes the items of a basket locks the basket first. Returns null for a user without one, for
    /// example a seeded account, unless it should be created.
    /// </summary>
    Task<Basket?> LockBasketAsync(string userId, bool createMissing = false, CancellationToken cancellationToken = default);
}
