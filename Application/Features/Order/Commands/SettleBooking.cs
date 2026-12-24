using Application.Contracts.Persistence;
using Application.Features.Wallet;
using Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Order.Commands;

/// <summary>
/// Pays the company for one finished booking and completes it. Returns false when that is not possible now, and the
/// booking then stays as it is until the next attempt.
/// </summary>
public record SettleBooking(Guid BookingId) : IRequest<bool>
{
    /// <summary>Days after the end of the tour in which a problem can still be reported.</summary>
    public const int DaysAfterEnd = 4;
}

public class SettleBookingHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    IUserRepository userRepository,
    WalletLedger ledger,
    TimeProvider clock,
    ILogger<SettleBookingHandler> logger) : IRequestHandler<SettleBooking, bool>
{
    public Task<bool> Handle(SettleBooking request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(() => SettleAsync(request.BookingId, cancellationToken), cancellationToken);

    private async Task<bool> SettleAsync(Guid bookingId, CancellationToken cancellationToken)
    {
        await unitOfWork.LockBookingsAsync([bookingId], cancellationToken);
        await unitOfWork.LockPaymentsAsync([bookingId], cancellationToken);
        var booking = await context.TourBookings
            .Include(x => x.TourSchedule)
            .ThenInclude(x => x.Tour)
            .FirstOrDefaultAsync(x => x.Id == bookingId, cancellationToken);

        var now = clock.GetUtcNow();
        // Another run or a cancellation may have been faster
        if (booking is null || !booking.IsPaid() || !booking.TourSchedule.IsAfterEndDate(SettleBooking.DaysAfterEnd, now))
        {
            return false;
        }

        var payment = await context.Payments.FirstOrDefaultAsync(x => x.BookingId == bookingId, cancellationToken);
        if (payment is null || !payment.IsPaid()) return Skip(bookingId, "it has no completed payment");

        // A deleted company still gets the money for tours that took place
        var tour = booking.TourSchedule.Tour;
        var company = await context.Companies
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == tour.CompanyId, cancellationToken);
        if (company is null) return Skip(bookingId, "the tour has no company");

        var settlement = new Settlement(bookingId, payment.NetCost, company.CommissionRate, now);
        if (settlement.Amount > 0)
        {
            var receiverWalletId = await userRepository.GetOperatorWalletIdAsync(company.Id);
            if (receiverWalletId is null) return Skip(bookingId, "the company has no active operator");

            var transactionCode = await ledger.PayOutAsync(receiverWalletId.Value, settlement.Amount,
                $"Tất toán đơn {booking.Code}, tour {tour.Code} ngày {booking.TourSchedule.OpenDate:dd/MM/yyyy}",
                cancellationToken);
            if (transactionCode is null) return Skip(bookingId, "the balance of the platform is too low");

            settlement.PaidWith(transactionCode);
        }

        context.Settlements.Add(settlement);
        booking.Complete(booking.Remark);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private bool Skip(Guid bookingId, string reason)
    {
        logger.LogWarning("Booking {BookingId} was not settled because {Reason}", bookingId, reason);
        return false;
    }
}
