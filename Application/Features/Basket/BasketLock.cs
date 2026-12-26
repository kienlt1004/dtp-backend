using Application.Contracts.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Basket;

public static class BasketLock
{
    /// <summary>
    /// The basket with its items, locked until the end of the transaction. Items of deleted departures, which customers
    /// do not see any more, are removed on the way.
    /// </summary>
    public static async Task<Domain.Entities.Basket?> LockBasketWithItemsAsync(this IUnitOfWork unitOfWork,
        IDtpDbContext context, string userId, bool createMissing, CancellationToken cancellationToken)
    {
        var basket = await unitOfWork.LockBasketAsync(userId, createMissing, cancellationToken);
        if (basket is null) return null;

        // Loading them puts them into the basket
        await context.TourBasketItems.Where(x => x.BasketId == basket.Id).LoadAsync(cancellationToken);
        var deletedIds = await context.TourBasketItems
            .Where(x => x.BasketId == basket.Id && x.TourSchedule.IsDeleted)
            .Select(x => x.TourScheduleId)
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var id in deletedIds) basket.DeleteItem(id);

        return basket;
    }
}
