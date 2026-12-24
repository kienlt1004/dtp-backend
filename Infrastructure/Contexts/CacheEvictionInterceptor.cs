using Application.Contracts.Caching;
using Application.Contracts.Persistence;
using Domain.DataModel;
using Domain.Entities;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Contexts;

/// <summary>
/// Empties the caches when something they show was changed, once that is committed. It sees every save, so handlers need
/// not think of it. It does not see <c>ExecuteUpdate</c>, <c>ExecuteDelete</c> and SQL: evict after them by hand.
/// </summary>
public class CacheEvictionInterceptor(IServiceProvider services, RedisCacheService cache,
    ILogger<CacheEvictionInterceptor> logger) : SaveChangesInterceptor
{
    // What GetTours and GetTourDetail read. Seats, bookings and categories are not in their answers
    private static readonly HashSet<Type> ShownWithTours =
    [
        typeof(Tour), typeof(TourSchedule), typeof(TicketType), typeof(TourDestination), typeof(DestinationActivity),
        typeof(Destination), typeof(Rating), typeof(Company), typeof(ImageUrl)
    ];

    private bool _toursChanged;
    private bool _companiesChanged;

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var changed = eventData.Context!.ChangeTracker.Entries()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();
        _toursChanged = changed.Any(x => ShownWithTours.Contains(x.Metadata.ClrType));
        _companiesChanged = changed.Any(IsShownWithCompanies);

        return ValueTask.FromResult(result);
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        var evictions = new List<Func<Task>>();
        if (_toursChanged) evictions.Add(() => cache.EvictByTagAsync(CacheNames.PublicTours, CancellationToken.None).AsTask());
        if (_companiesChanged) evictions.Add(() => cache.RemoveDataAsync(CacheNames.Companies));

        foreach (var evict in evictions)
        {
            if (eventData.Context!.Database.CurrentTransaction is not null)
            {
                // Not in the constructor, because the unit of work needs the context
                services.GetRequiredService<IUnitOfWork>().AfterCommit(evict);
                continue;
            }

            try
            {
                await evict();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "A cache could not be emptied after a change");
            }
        }

        return result;
    }

    /// <summary>The list also has the numbers of tours and staff.</summary>
    private static bool IsShownWithCompanies(EntityEntry entry) => entry.Entity switch
    {
        Company => true,
        Tour => entry.State != EntityState.Modified,
        User => entry.State != EntityState.Modified || HasOtherCompany(entry),
        _ => false
    };

    private static bool HasOtherCompany(EntityEntry user)
    {
        var companyId = user.Property(nameof(User.CompanyId));
        return !Equals(companyId.OriginalValue, companyId.CurrentValue);
    }
}
