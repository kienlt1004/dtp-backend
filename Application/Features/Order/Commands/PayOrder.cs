using Application.Contracts.Job;
using Application.Contracts.Persistence;
using Application.Extensions;
using Application.Features.Wallet;
using Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Order.Commands;

public record PayOrder(long OrderCode, int Amount, string RefCode) : IRequest;

/// <summary>
/// Handles a transfer that PayOS reported. It is recorded once, however often it is reported: it either pays the order,
/// or is added to the balance of the customer when the order cannot be paid with it.
/// </summary>
public class PayOrderHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    WalletLedger ledger,
    IHangfireStorageService storageService,
    IOrderJobService jobService,
    TimeProvider clock,
    ILogger<PayOrderHandler> logger) : IRequestHandler<PayOrder>
{
    public Task Handle(PayOrder request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(() => ReceiveAsync(request, cancellationToken), cancellationToken);

    private async Task ReceiveAsync(PayOrder request, CancellationToken cancellationToken)
    {
        if (request.Amount <= 0)
        {
            // Sending it again would not help
            logger.LogWarning("PayOS reported {Amount} for order {OrderCode}, which is ignored", request.Amount, request.OrderCode);
            return;
        }

        var bookingId = await context.TourBookings
            .Where(x => x.RefCode == request.OrderCode)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (bookingId is null)
        {
            // PayOS sends such a message to test the address
            logger.LogWarning("PayOS reported {Amount} with reference {Reference} for the unknown order {OrderCode}",
                request.Amount, request.RefCode, request.OrderCode);
            return;
        }

        await unitOfWork.LockBookingsAsync([bookingId.Value], cancellationToken);
        await unitOfWork.LockPaymentsAsync([bookingId.Value], cancellationToken);

        var isKnown = await context.PaymentReceipts.AnyAsync(
            x => x.OrderCode == request.OrderCode && x.Reference == request.RefCode, cancellationToken);
        if (isKnown) return;

        var booking = await context.TourBookings
            .IncludeOrderDetails()
            .SingleAsync(x => x.Id == bookingId, cancellationToken);
        var payment = await context.Payments.FirstOrDefaultAsync(x => x.BookingId == bookingId, cancellationToken);
        var paysOrder = booking.IsPaymentProcessing() && payment is not null && payment.IsPending()
                        && payment.NetCost == request.Amount;

        string transactionCode;
        if (paysOrder)
        {
            transactionCode = await ledger.ReceivePaymentAsync(booking.UserId, request.Amount,
                $"Thanh toan booking: {request.OrderCode}", cancellationToken);
            payment!.PurchaseBooking(transactionCode, request.RefCode);
            unitOfWork.AfterCommit(() =>
            {
                jobService.PaidCheck(storageService.GetScheduleJobIdByArgId(nameof(IOrderJobService.CancelOrder), booking.Id));
                return Task.CompletedTask;
            });
        }
        else
        {
            logger.LogWarning(
                "PayOS reported {Amount} with reference {Reference} for order {OrderCode}, which is {Status} and expects {Expected}. The money goes to the wallet of the customer",
                request.Amount, request.RefCode, request.OrderCode, booking.Status, payment?.NetCost);
            transactionCode = await ledger.DepositAsync(booking.UserId, request.Amount,
                $"Hoan tien vao vi, booking: {request.OrderCode}", cancellationToken);
        }

        context.PaymentReceipts.Add(new PaymentReceipt(request.OrderCode, request.RefCode, request.Amount, booking.Id,
            transactionCode, !paysOrder, clock.GetUtcNow()));
        await context.SaveChangesAsync(cancellationToken);
    }
}