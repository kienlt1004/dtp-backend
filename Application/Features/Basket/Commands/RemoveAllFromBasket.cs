using Application.Contracts;
using Application.Contracts.Persistence;
using MediatR;

namespace Application.Features.Basket.Commands;

public record RemoveAllFromBasket() : IRequest;

public class RemoveAllFromBasketHandler(IDtpDbContext context, IUnitOfWork unitOfWork, IUserContextService userService) : IRequestHandler<RemoveAllFromBasket>
{
    public Task Handle(RemoveAllFromBasket request, CancellationToken cancellationToken) => unitOfWork.ExecuteAsync(async () =>
    {
        var basket = await unitOfWork.LockBasketWithItemsAsync(context, userService.GetCurrentUserId()!, false,
            cancellationToken);
        if (basket is null) return;

        basket.EmptyBasket();
        await context.SaveChangesAsync(cancellationToken: cancellationToken);
    }, cancellationToken);
}