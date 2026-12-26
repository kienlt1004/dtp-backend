using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Extensions;
using Application.Features.Basket.Queries;
using Domain.Common;
using Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Basket.Commands;

/// <param name="Quantity">The new quantity, not a difference. Zero removes the item.</param>
/// <param name="KnownNetCost">
/// The price that the customer was shown and accepts. When it is the current one, its change is not reported any more.
/// </param>
public record BasketItemUpdate(Guid TourScheduleId, Guid TicketTypeId, int? Quantity, decimal? KnownNetCost = null);

/// <summary>Changes the named items: all of them, or none when one is refused. Answers with the whole basket.</summary>
public record UpdateBasket(List<BasketItemUpdate> Items) : IRequest<IEnumerable<BasketTourItemResponse>>;

public class UpdateBasketHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    IUserContextService userService,
    ISender sender) : IRequestHandler<UpdateBasket, IEnumerable<BasketTourItemResponse>>
{
    public Task<IEnumerable<BasketTourItemResponse>> Handle(UpdateBasket request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(() => UpdateAsync(request, cancellationToken), cancellationToken);

    private async Task<IEnumerable<BasketTourItemResponse>> UpdateAsync(UpdateBasket request,
        CancellationToken cancellationToken)
    {
        Validate(request.Items);

        var basket = await unitOfWork.LockBasketWithItemsAsync(context, userService.GetCurrentUserId()!, false,
            cancellationToken);
        var prices = await GetPricesAsync(request.Items, cancellationToken);

        foreach (var (scheduleId, ticketTypeId, quantity, knownNetCost) in request.Items)
        {
            var item = basket?.FindItem(scheduleId, ticketTypeId);
            if (quantity == 0)
            {
                // Already gone is fine, for example after a double click
                if (item is not null) basket!.DeleteItem(item);
                continue;
            }

            if (item is null) throw new NotFoundException("Item not found in the basket");

            item.ChangeQuantity(quantity!.Value);
            if (knownNetCost is not null && prices.TryGetValue((scheduleId, ticketTypeId), out var netCost)
                                         && netCost == knownNetCost)
            {
                item.SeePrice(netCost);
            }
        }

        await context.SaveChangesAsync(cancellationToken);
        return await sender.Send(new GetBaskets(), cancellationToken);
    }

    private static void Validate(List<BasketItemUpdate> items)
    {
        if (items.Count == 0) throw new BadRequestException("At least one item is required");
        if (items.Any(x => x is null)) throw new BadRequestException("An item is missing");
        if (items.Any(x => x.Quantity is null or < 0 or > TourBasketItem.MaxQuantity))
            throw new BadRequestException($"Quantity must be between 0 and {TourBasketItem.MaxQuantity}");
        if (items.DistinctBy(x => (x.TourScheduleId, x.TicketTypeId)).Count() != items.Count)
            throw new BadRequestException("Each item can be named only once");
    }

    private async Task<Dictionary<(Guid, Guid), decimal>> GetPricesAsync(List<BasketItemUpdate> items,
        CancellationToken cancellationToken)
    {
        var scheduleIds = items.Where(x => x.KnownNetCost is not null).Select(x => x.TourScheduleId).Distinct().ToList();
        if (scheduleIds.Count == 0) return [];

        return await context.TourScheduleTicket.IsDeleted(false)
            .Where(x => scheduleIds.Contains(x.TourScheduleId))
            .Select(x => new { x.TourScheduleId, x.TicketTypeId, x.NetCost })
            .ToDictionaryAsync(x => (x.TourScheduleId, x.TicketTypeId), x => x.NetCost, cancellationToken);
    }
}
