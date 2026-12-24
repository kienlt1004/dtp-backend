using Application.Contracts.Caching;
using Application.Contracts.Payments;
using Application.Contracts.Persistence;
using Application.Extensions;
using Application.Features.Wallet;
using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Payment;

/// <summary>
/// The only way to cancel a booking. The booking, its payment and the refund change together or not at all, and the
/// PayOS link is cancelled once that is saved.
/// </summary>
public class BookingCancellation(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    WalletLedger ledger,
    ISystemSettingService settings,
    IPaymentGateway gateway,
    TimeProvider clock,
    ILogger<BookingCancellation> logger)
{
    /// <summary>For the customer. The refund depends on <see cref="RefundPolicy"/>.</summary>
    public Task CancelByCustomerAsync(Guid bookingId, string? remark, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            var policy = await RefundPolicy.LoadAsync(settings);
            var bookings = await LockAsync([bookingId], cancellationToken);
            var now = clock.GetUtcNow();
            await CancelAsync(bookings, remark, now, (booking, paidAmount) => policy.GetRefund(booking, paidAmount, now),
                cancellationToken);
        }, cancellationToken);

    /// <summary>
    /// For the company or an admin. Cancels every open booking of the schedules and refunds the whole price. Paid
    /// bookings of a schedule that already started stay as they are and are settled later.
    /// </summary>
    public Task CancelSchedulesAsync(IReadOnlyCollection<Guid> scheduleIds, string? remark,
        CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            // Nobody can place an order while these are locked
            await unitOfWork.LockScheduleTicketsAsync(scheduleIds, cancellationToken);
            var bookingIds = await context.TourBookings
                .Where(x => scheduleIds.Contains(x.TourScheduleId)
                            && x.Status != BookingStatus.Cancelled && x.Status != BookingStatus.Completed)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);

            var loaded = await LockAsync(bookingIds, cancellationToken);
            var now = clock.GetUtcNow();
            var bookings = loaded
                .Where(x => IsUnpaid(x) || (x.IsPaid() && !x.TourSchedule.IsStarted(now)))
                .ToList();
            await CancelAsync(bookings, remark, now, (_, paidAmount) => paidAmount, cancellationToken);
        }, cancellationToken);

    /// <summary>For bookings that were not paid in time. Does nothing when the booking was paid or cancelled meanwhile.</summary>
    public Task ExpireAsync(Guid bookingId, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            var bookings = (await LockAsync([bookingId], cancellationToken)).Where(IsUnpaid).ToList();
            if (bookings.Count == 0) return;

            await CancelAsync(bookings, null, clock.GetUtcNow(), (_, _) => 0, cancellationToken);
            logger.LogInformation("Cancelling order by system {BookingId}", bookingId);
        }, cancellationToken);

    private static bool IsUnpaid(TourBooking booking) =>
        booking.Status is BookingStatus.Submitted or BookingStatus.AwaitingPayment;

    private async Task<List<TourBooking>> LockAsync(IReadOnlyCollection<Guid> bookingIds, CancellationToken cancellationToken)
    {
        if (bookingIds.Count == 0) return [];

        await unitOfWork.LockBookingsAsync(bookingIds, cancellationToken);
        await unitOfWork.LockPaymentsAsync(bookingIds, cancellationToken);
        return await context.TourBookings
            .IncludeOrderDetails()
            .Where(x => bookingIds.Contains(x.Id))
            .ToListAsync(cancellationToken);
    }

    private async Task CancelAsync(IReadOnlyCollection<TourBooking> bookings, string? remark, DateTimeOffset now,
        Func<TourBooking, decimal, decimal> getRefund, CancellationToken cancellationToken)
    {
        var bookingIds = bookings.Select(x => x.Id).ToList();
        var payments = await context.Payments
            .Where(x => bookingIds.Contains(x.BookingId))
            .ToDictionaryAsync(x => x.BookingId, cancellationToken);
        var refunds = new List<Refund>();

        foreach (var booking in bookings)
        {
            booking.Cancel(now, remark);

            if (!payments.TryGetValue(booking.Id, out var payment)) continue;

            if (payment.IsPending())
            {
                payment.Cancel();
                // Also without a known link: the request that created it may have died before saving it
                CancelLinkAfterCommit(booking.RefCode);
            }
            else if (payment.IsPaid())
            {
                var amount = getRefund(booking, payment.NetCost);

                // Without a refund the payment stays completed, because the money was received and kept
                if (amount <= 0) continue;

                payment.Refund();
                refunds.Add(new Refund(booking.UserId, amount, booking.Code));
            }
        }

        await context.SaveChangesAsync(cancellationToken);
        await ledger.RefundAsync(refunds, cancellationToken);
    }

    private void CancelLinkAfterCommit(long orderCode) => unitOfWork.AfterCommit(async () =>
    {
        try
        {
            await gateway.CancelLinkAsync(orderCode, "Order was cancelled");
        }
        catch (Exception ex)
        {
            // Money that still arrives goes to the wallet of the customer
            logger.LogWarning(ex, "The payment link of order {OrderCode} could not be cancelled", orderCode);
        }
    });
}
