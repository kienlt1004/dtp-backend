using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Features.Payment;
using Functional.Option;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Order.Commands;

public record CancelOrder(Guid Id, string? Remark) : IRequest<Option<Guid>>;

public class CancelOrderHandler(
    IDtpDbContext context,
    IUserContextService userService,
    BookingCancellation cancellation)
    : IRequestHandler<CancelOrder, Option<Guid>>
{
    public async Task<Option<Guid>> Handle(CancelOrder request, CancellationToken cancellationToken)
    {
        var userId = userService.GetCurrentUserId()!;
        if (!await context.TourBookings.AnyAsync(x => x.UserId == userId && x.Id == request.Id, cancellationToken))
        {
            return Option.None;
        }

        await cancellation.CancelByCustomerAsync(request.Id, request.Remark, cancellationToken);
        return Option.Some(request.Id);
    }
}