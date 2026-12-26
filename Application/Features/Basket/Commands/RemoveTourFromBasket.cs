using Application.Contracts;
using Application.Contracts.Persistence;
using MediatR;

namespace Application.Features.Basket.Commands;

public record RemoveTourFromBasket(Guid TourScheduleId) : IRequest;

public class RemoveTourFromBasketHandler(IDtpDbContext context, IUnitOfWork unitOfWork, IUserContextService userService) : IRequestHandler<RemoveTourFromBasket>
{
    public Task Handle(RemoveTourFromBasket request, CancellationToken cancellationToken) => unitOfWork.ExecuteAsync(async () =>
    {
        var basket = await unitOfWork.LockBasketWithItemsAsync(context, userService.GetCurrentUserId()!, false,
            cancellationToken);
        if (basket is null) return;

        basket.DeleteItem(request.TourScheduleId);
        await context.SaveChangesAsync(cancellationToken: cancellationToken);
    }, cancellationToken);
}