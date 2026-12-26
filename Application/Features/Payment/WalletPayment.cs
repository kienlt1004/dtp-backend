using Application.Contracts.Job;
using Application.Contracts.Payments;
using Application.Contracts.Persistence;
using Application.Extensions;
using Application.Features.Wallet;
using Domain.Common;
using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PaymentEntity = Domain.Entities.Payment;

namespace Application.Features.Payment;

/// <summary>
/// Pays an order with the balance of the customer. The money goes to the pool of the platform like that of PayOS, so
/// refunds and settlement do not care how an order was paid. The caller checks the OTP and the owner.
/// </summary>
public class WalletPayment(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    WalletLedger ledger,
    IPaymentGateway gateway,
    IOrderJobService jobService,
    TimeProvider clock,
    ILogger<WalletPayment> logger)
{
    /// <summary>Also succeeds, and changes nothing, when the order was already paid from the wallet.</summary>
    public Task<TourBooking> PayAsync(Guid bookingId, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(async () =>
        {
            await unitOfWork.LockBookingsAsync([bookingId], cancellationToken);
            await unitOfWork.LockPaymentsAsync([bookingId], cancellationToken);
            var order = await context.TourBookings
                .IncludeOrderDetails()
                .SingleAsync(x => x.Id == bookingId, cancellationToken);
            var payment = await context.Payments.FirstOrDefaultAsync(x => x.BookingId == bookingId, cancellationToken);

            if (order.IsPaid() && payment is { Method: PaymentMethod.InApp } && payment.IsPaid()) return order;

            // The customer may have started with PayOS and changed their mind
            var hasLink = order.IsPaymentProcessing() && payment is not null && payment.IsPending();
            if (!hasLink) order.WaitingForPayment();

            var now = clock.GetUtcNow();
            if (order.IsOverdue(now)) throw new BadRequestException("The time to pay this order is over");
            if (order.TourSchedule.IsStarted(now)) throw new ConflictException("Tour schedule is already started");
            await context.EnsureTourIsOpenAsync(order, cancellationToken);

            await PayAsync(order, payment, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);

            unitOfWork.AfterCommit(() =>
            {
                jobService.PaidCheck(order.CancellationJobId);
                return Task.CompletedTask;
            });
            if (hasLink)
            {
                unitOfWork.AfterCommit(() =>
                    gateway.TryCancelLinkAsync(order.RefCode, "Order was paid from the wallet", logger));
            }

            return order;
        }, cancellationToken);

    private async Task PayAsync(TourBooking order, PaymentEntity? payment, CancellationToken cancellationToken)
    {
        var amount = payment?.NetCost ?? Money.RoundToDong(order.NetCost());
        if (amount <= 0)
        {
            context.Payments.Add(PaymentEntity.Free(order.Id));
            order.Purchase();
            return;
        }

        if (payment is null)
        {
            payment = new PaymentEntity(order.Id, null, amount);
            context.Payments.Add(payment);
        }

        if (!await context.Wallets.AnyAsync(x => x.UserId == order.UserId, cancellationToken))
        {
            throw new NotFoundException("Wallet not found");
        }

        var transactionCode = await ledger.PayInAppAsync(order.UserId, amount,
            $"Thanh toán đơn {order.Code} bằng ví", cancellationToken);
        payment.PurchaseFromWallet(transactionCode);
    }
}
