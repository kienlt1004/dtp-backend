using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Extensions;
using Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Basket.Commands;

public record BasketItemRequest(Guid TourScheduleId, Guid TicketTypeId, int Quantity = 1);

public record AddTourToBasket(List<BasketItemRequest> Items) : IRequest;

/// <summary>
/// Refuses what can never be ordered, with the same rules as an order. Free seats are not checked: a basket reserves
/// nothing, and they can change at any time.
/// </summary>
public class AddTourToBasketHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    IUserContextService userService,
    TimeProvider clock) : IRequestHandler<AddTourToBasket>
{
    public Task Handle(AddTourToBasket request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(() => AddAsync(request, cancellationToken), cancellationToken);

    private async Task AddAsync(AddTourToBasket request, CancellationToken cancellationToken)
    {
        if (request.Items.Any(x => x is null)) throw new BadRequestException("An item is missing");

        var basket = (await unitOfWork.LockBasketWithItemsAsync(context, userService.GetCurrentUserId()!, true,
            cancellationToken))!;

        var scheduleIds = request.Items.Select(x => x.TourScheduleId).Distinct().ToList();
        var schedules = await context.TourSchedules.AsNoTracking()
            .IsDeleted(false)
            .Include(x => x.TourScheduleTickets)
            .Where(x => scheduleIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        var tourIds = schedules.Values.Select(x => x.TourId).Distinct().ToList();
        var openTourIds = await context.Tours.OpenForCustomers()
            .Where(x => tourIds.Contains(x.Id))
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);

        var now = clock.GetUtcNow();
        foreach (var item in request.Items)
        {
            if (!schedules.TryGetValue(item.TourScheduleId, out var schedule))
                throw new BadRequestException("Tour schedule not found");
            if (!openTourIds.Contains(schedule.TourId)) throw new BadRequestException(OpenTours.ClosedMessage);
            if (schedule.IsStarted(now)) throw new ConflictException("Tour schedule is already started");
            var ticket = schedule.FindTicket(item.TicketTypeId)
                         ?? throw new BadRequestException("Ticket type is not available on this schedule");

            basket.AddItem(item.TourScheduleId, item.TicketTypeId, item.Quantity, ticket.NetCost);
        }

        await context.SaveChangesAsync(cancellationToken);
    }
}