using Domain.Common;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Application.Extensions;

public static class QueryableExtensions
{
    public static IQueryable<T> IsDeleted<T>(this IQueryable<T> source, bool isDeleted) where T : SoftDeleteEntity
    {
        if (source == null)
            throw new ArgumentNullException(nameof(source));

        return source.Where(x => x.IsDeleted == isDeleted);
    }
    
    /// <summary>Everything that a booking needs to change its status and to tell the customer about it.</summary>
    public static IQueryable<TourBooking> IncludeOrderDetails(this IQueryable<TourBooking> query) => query
        .Include(x => x.Tickets)
        .ThenInclude(x => x.TicketType)
        .Include(x => x.TourSchedule)
        .ThenInclude(x => x.Tour)
        .AsSingleQuery();

    public static IQueryable<T> ApplyNoTracking<T>(this IQueryable<T> query, bool noTracking) where T : class =>
        noTracking ? query.AsNoTracking() : query;
}