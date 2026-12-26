using System.Data;
using Application.Contracts.Persistence;
using Domain.Entities;
using Domain.ValueObject;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MySql.Data.MySqlClient;

namespace Infrastructure.Contexts;

public class UnitOfWork(DtpDbContext context, ILogger<UnitOfWork> logger) : IUnitOfWork
{
    private const int MaxAttempts = 4;

    private readonly List<Func<Task>> _afterCommit = new();

    public Task ExecuteAsync(Func<Task> work, CancellationToken cancellationToken = default) =>
        ExecuteAsync(async () =>
        {
            await work();
            return true;
        }, cancellationToken);

    public async Task<T> ExecuteAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken = default)
    {
        if (context.Database.CurrentTransaction is not null) return await work();

        for (var attempt = 1;; attempt++)
        {
            try
            {
                return await RunAsync(work, _ => true, cancellationToken);
            }
            catch (Exception ex) when (attempt < MaxAttempts && IsDeadlock(ex))
            {
                logger.LogWarning(ex, "Deadlock in attempt {Attempt} of {MaxAttempts}, trying again", attempt, MaxAttempts);
                await Task.Delay(Random.Shared.Next(20, 100) * attempt, cancellationToken);
            }
        }
    }

    /// <summary>Runs a whole request in one transaction, and commits when the work returns true.</summary>
    public Task ExecuteRequestAsync(Func<Task<bool>> work) => RunAsync(work, isSuccess => isSuccess, default);

    public void AfterCommit(Func<Task> action)
    {
        EnsureTransaction();
        _afterCommit.Add(action);
    }

    public Task LockCompanyAsync(Guid companyId, CancellationToken cancellationToken = default) =>
        LockAsync<Company>($"SELECT * FROM `Companies` WHERE `Id` = {companyId} FOR UPDATE",
            (x, y) => x.Id == y.Id, cancellationToken);

    public async Task LockScheduleTicketsAsync(IEnumerable<Guid> scheduleIds, CancellationToken cancellationToken = default)
    {
        foreach (var id in InLockOrder(scheduleIds))
        {
            await LockAsync<TourScheduleTicket>(
                $"SELECT * FROM `TourScheduleTicket` FORCE INDEX (PRIMARY) WHERE `TourScheduleId` = {id} ORDER BY `TicketTypeId` FOR UPDATE",
                (x, y) => x.TourScheduleId == y.TourScheduleId && x.TicketTypeId == y.TicketTypeId, cancellationToken);
        }
    }

    public Task LockVoucherAsync(Guid voucherId, CancellationToken cancellationToken = default) =>
        LockAsync<Voucher>($"SELECT * FROM `Voucher` WHERE `Id` = {voucherId} FOR UPDATE",
            (x, y) => x.Id == y.Id, cancellationToken);

    public async Task LockBookingsAsync(IEnumerable<Guid> bookingIds, CancellationToken cancellationToken = default)
    {
        foreach (var id in InLockOrder(bookingIds))
        {
            await LockAsync<TourBooking>($"SELECT * FROM `TourBookings` WHERE `Id` = {id} FOR UPDATE",
                (x, y) => x.Id == y.Id, cancellationToken);
        }
    }

    public async Task LockPaymentsAsync(IEnumerable<Guid> bookingIds, CancellationToken cancellationToken = default)
    {
        foreach (var id in InLockOrder(bookingIds))
        {
            await LockAsync<Payment>($"SELECT * FROM `Payments` WHERE `BookingId` = {id} FOR UPDATE",
                (x, y) => x.Id == y.Id, cancellationToken);
        }
    }

    public Task LockExternalTransactionAsync(Guid externalTransactionId, CancellationToken cancellationToken = default) =>
        LockAsync<ExternalTransaction>(
            $"SELECT * FROM `ExternalTransaction` WHERE `Id` = {externalTransactionId} FOR UPDATE",
            (x, y) => x.Id == y.Id, cancellationToken);

    public Task LockDepositAsync(Guid depositId, CancellationToken cancellationToken = default) =>
        LockAsync<DepositRequest>($"SELECT * FROM `DepositRequests` WHERE `Id` = {depositId} FOR UPDATE",
            (x, y) => x.Id == y.Id, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, Wallet>> LockWalletsAsync(IEnumerable<Guid> walletIds,
        CancellationToken cancellationToken = default)
    {
        var wallets = new Dictionary<Guid, Wallet>();
        foreach (var id in InLockOrder(walletIds))
        {
            var locked = await LockAsync<Wallet>($"SELECT * FROM `Wallets` WHERE `Id` = {id} FOR UPDATE",
                (x, y) => x.Id == y.Id, cancellationToken);
            wallets.Add(id, locked.Single());
        }

        return wallets;
    }

    public async Task<Basket?> LockBasketAsync(string userId, bool createMissing = false,
        CancellationToken cancellationToken = default)
    {
        var basket = (await LockAsync()).SingleOrDefault();
        if (basket is not null || !createMissing) return basket;

        // When another request creates it at the same time, this waits for it and keeps its basket
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO `Baskets` (`Id`, `UserId`) VALUES ({Guid.NewGuid()}, {userId}) ON DUPLICATE KEY UPDATE `UserId` = `UserId`",
            cancellationToken);
        return (await LockAsync()).Single();

        Task<List<Basket>> LockAsync() => LockAsync<Basket>($"SELECT * FROM `Baskets` WHERE `UserId` = {userId} FOR UPDATE",
            (x, y) => x.Id == y.Id, cancellationToken);
    }

    /// <summary>Locks the rows and returns them tracked, with the values that were read under the lock.</summary>
    private async Task<List<T>> LockAsync<T>(FormattableString sql, Func<T, T, bool> isSameRow,
        CancellationToken cancellationToken) where T : class
    {
        EnsureTransaction();

        // A query filter would wrap the statement into another one
        var rows = await context.Set<T>().FromSqlInterpolated(sql).IgnoreQueryFilters().AsNoTracking()
            .ToListAsync(cancellationToken);
        var tracked = context.ChangeTracker.Entries<T>().ToList();
        var result = new List<T>();
        foreach (var row in rows)
        {
            var entry = tracked.Find(x => isSameRow(x.Entity, row));
            if (entry is null)
            {
                result.Add(context.Attach(row).Entity);
                continue;
            }

            if (entry.State != EntityState.Unchanged)
            {
                throw new InvalidOperationException($"Save the changes of {typeof(T).Name} before locking it again.");
            }

            // The original values too, because going back to Unchanged restores them
            entry.OriginalValues.SetValues(row);
            entry.CurrentValues.SetValues(row);
            entry.State = EntityState.Unchanged;
            result.Add(entry.Entity);
        }

        return result;
    }

    private async Task<T> RunAsync<T>(Func<Task<T>> work, Func<T, bool> shouldCommit, CancellationToken cancellationToken)
    {
        T result;
        await using (var transaction =
                     await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken))
        {
            try
            {
                result = await work();

                if (!shouldCommit(result))
                {
                    Discard();
                    await transaction.RollbackAsync(CancellationToken.None);
                    return result;
                }

                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (Exception)
            {
                Discard();
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    // The server already rolled back, for example after a deadlock. The first error is the one to report
                    logger.LogWarning(ex, "Rollback failed");
                }

                throw;
            }
        }

        await RunAfterCommitAsync();
        return result;
    }

    private void Discard()
    {
        context.ChangeTracker.Clear();
        _afterCommit.Clear();
    }

    private async Task RunAfterCommitAsync()
    {
        var actions = _afterCommit.ToList();
        _afterCommit.Clear();

        foreach (var action in actions)
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "A step after the commit failed");
            }
        }
    }

    private void EnsureTransaction()
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("This needs a transaction, see ExecuteAsync.");
        }
    }

    private static IEnumerable<Guid> InLockOrder(IEnumerable<Guid> ids) =>
        ids.Distinct().OrderBy(x => x.ToString(), StringComparer.Ordinal);

    private static bool IsDeadlock(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is MySqlException { Number: (int)MySqlErrorCode.LockDeadlock or (int)MySqlErrorCode.LockWaitTimeout })
            {
                return true;
            }
        }

        return false;
    }
}
