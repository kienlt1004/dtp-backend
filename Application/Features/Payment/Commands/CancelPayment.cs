using Application.Contracts;
using Application.Contracts.Persistence;
using Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Payment.Commands;

public record CancelPayment(string Id) : IRequest;

public class CancelPaymentHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    IUserContextService service,
    BookingCancellation cancellation) : IRequestHandler<CancelPayment>
{
    public Task Handle(CancelPayment request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            var userId = service.GetCurrentUserId()!;
            var bookingId = await context.Payments
                .Where(x => x.PaymentLinkId == request.Id && x.Booking.UserId == userId)
                .Select(x => (Guid?)x.BookingId)
                .FirstOrDefaultAsync(cancellationToken);
            if (bookingId is null) return;

            await unitOfWork.LockBookingsAsync([bookingId.Value], cancellationToken);
            await unitOfWork.LockPaymentsAsync([bookingId.Value], cancellationToken);
            var payment = await context.Payments.SingleAsync(x => x.BookingId == bookingId, cancellationToken);

            // A paid order is cancelled through the order, which knows about refunds
            if (!payment.IsPending())
            {
                throw new ConflictException($"Can't cancel this payment. Status: {payment.Status}");
            }

            await cancellation.CancelByCustomerAsync(bookingId.Value, null, cancellationToken);
        }, cancellationToken);
}