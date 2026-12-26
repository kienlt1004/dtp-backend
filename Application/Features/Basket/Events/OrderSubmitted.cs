using Application.Contracts.Persistence;
using MediatR;

namespace Application.Features.Basket.Events;

public record OrderSubmittedEvent(string UserId, Guid TourScheduleId) : INotification;

public class OrderSubmittedHandler(IDtpDbContext context, IUnitOfWork unitOfWork) : INotificationHandler<OrderSubmittedEvent>
{
    public async Task Handle(OrderSubmittedEvent notification, CancellationToken cancellationToken)
    {
        var basket = await unitOfWork.LockBasketAsync(notification.UserId, cancellationToken: cancellationToken);
        if (basket is not null)
        {
            var basketItem = context.TourBasketItems.Where(i
                => i.TourScheduleId == notification.TourScheduleId
                   && i.BasketId == basket.Id).ToList();
            context.TourBasketItems.RemoveRange(basketItem);
            await context.SaveChangesAsync(cancellationToken: cancellationToken);
        }
    }
}