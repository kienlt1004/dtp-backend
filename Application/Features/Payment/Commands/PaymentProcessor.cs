using System.ComponentModel.DataAnnotations;
using Application.Contracts;
using Application.Contracts.Payments;
using Application.Contracts.Persistence;
using Application.Extensions;
using Domain.Common;
using Domain.Entities;
using Domain.Enum;
using Functional.Option;
using PaymentEntity = Domain.Entities.Payment;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Payment.Commands;

public record UriResponse(string ReturnUrl, string CancelUrl);

public record PaymentProcessor : IRequest<Option<string>>
{
    public Guid BookingId { get; init; }
    public required UriResponse ResponseUrl { get; init; }

    /// <summary>PayOS when it is missing. Paying from the wallet needs an OTP, which the endpoint checks.</summary>
    [EnumDataType(typeof(PaymentMethod))]
    public PaymentMethod? Method { get; init; }
}

/// <summary>
/// Creates the PayOS link of an order. The order is reserved first and the link is requested without a transaction, so
/// no lock waits for PayOS and a second request cannot create a second link. <see cref="WalletPayment"/> needs no link.
/// </summary>
public class PaymentProcessorHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    IUserContextService service,
    IPaymentGateway gateway,
    WalletPayment walletPayment,
    TimeProvider clock,
    ILogger<PaymentProcessorHandler> logger)
    : IRequestHandler<PaymentProcessor, Option<string>>
{
    public async Task<Option<string>> Handle(PaymentProcessor request, CancellationToken cancellationToken)
    {
        var userId = service.GetCurrentUserId()!;
        if (!await context.TourBookings.AnyAsync(x => x.Id == request.BookingId && x.UserId == userId, cancellationToken))
        {
            return Option.None;
        }

        var order = request.Method == PaymentMethod.InApp
            ? await walletPayment.PayAsync(request.BookingId, cancellationToken)
            : await unitOfWork.ExecuteAsync(() => ReserveAsync(request.BookingId, cancellationToken), cancellationToken);
        if (order.IsPaid())
        {
            // There is nothing left to pay, so the client is sent to where PayOS would send it after a payment
            var separator = request.ResponseUrl.ReturnUrl.Contains('?') ? '&' : '?';
            return $"{request.ResponseUrl.ReturnUrl}{separator}code=00&cancel=false&status=PAID&orderCode={order.RefCode}";
        }

        // From here on the reservation has to be finished or undone, even when the client disconnects
        var link = await CreateLinkAsync(order, request.ResponseUrl);
        try
        {
            await unitOfWork.ExecuteAsync(() => AssignLinkAsync(order.Id, link));
        }
        catch (Exception)
        {
            await TryCancelLinkAsync(order.RefCode);
            throw;
        }

        return link.CheckoutUrl;
    }

    private async Task<TourBooking> ReserveAsync(Guid bookingId, CancellationToken cancellationToken)
    {
        await unitOfWork.LockBookingsAsync([bookingId], cancellationToken);
        var order = await context.TourBookings
            .IncludeOrderDetails()
            .SingleAsync(x => x.Id == bookingId, cancellationToken);

        var now = clock.GetUtcNow();
        order.WaitingForPayment();
        if (order.IsOverdue(now)) throw new BadRequestException("The time to pay this order is over");
        if (order.TourSchedule.IsStarted(now)) throw new ConflictException("Tour schedule is already started");
        await context.EnsureTourIsOpenAsync(order, cancellationToken);

        var amount = Money.RoundToDong(order.NetCost());
        if (amount > int.MaxValue) throw new BadRequestException("The order is too expensive for an online payment");

        if (amount > 0)
        {
            context.Payments.Add(new PaymentEntity(order.Id, null, amount));
        }
        else
        {
            context.Payments.Add(PaymentEntity.Free(order.Id));
            order.Purchase();
        }

        await context.SaveChangesAsync(cancellationToken);
        return order;
    }

    private async Task<PaymentLink> CreateLinkAsync(TourBooking order, UriResponse uriResponse)
    {
        try
        {
            return await gateway.CreateLinkAsync(new PaymentLinkRequest(
                order.RefCode,
                Money.RoundToDong(order.NetCost()),
                order.Tickets
                    .Select(x => new PaymentLinkItem(MapTicketKindToVietnamese(x.TicketType.TicketKind), x.Quantity, x.GrossCost))
                    .ToList(),
                uriResponse.ReturnUrl,
                uriResponse.CancelUrl,
                order.Name,
                order.Email,
                order.PhoneNumber,
                order.OverBookingTime()));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "PayOS did not create a link for order {OrderCode}", order.RefCode);

            // After a timeout the link may exist all the same
            await TryCancelLinkAsync(order.RefCode);
            await unitOfWork.ExecuteAsync(() => ReleaseAsync(order.Id));
            throw new BadRequestException("The payment could not be started. Please try again later.");
        }
    }

    private async Task AssignLinkAsync(Guid bookingId, PaymentLink link)
    {
        var payment = await LockPaymentAsync(bookingId);

        // Cancelled while PayOS created the link
        if (payment is null || payment.Status == PaymentStatus.Canceled)
        {
            throw new ConflictException("The order was cancelled");
        }

        // Paid from the wallet meanwhile, so nobody may get the link
        if (payment.Method == PaymentMethod.InApp) throw new ConflictException("The order is already paid");

        payment.AssignLink(link.Id);
        await context.SaveChangesAsync(CancellationToken.None);
    }

    private async Task ReleaseAsync(Guid bookingId)
    {
        var payment = await LockPaymentAsync(bookingId);
        if (payment is null || !payment.IsPending()) return;

        var order = await context.TourBookings.SingleAsync(x => x.Id == bookingId);
        order.PaymentNotStarted();
        context.Payments.Remove(payment);
        await context.SaveChangesAsync(CancellationToken.None);
    }

    private async Task<PaymentEntity?> LockPaymentAsync(Guid bookingId)
    {
        await unitOfWork.LockBookingsAsync([bookingId]);
        await unitOfWork.LockPaymentsAsync([bookingId]);
        return await context.Payments.FirstOrDefaultAsync(x => x.BookingId == bookingId);
    }

    private async Task TryCancelLinkAsync(long orderCode)
    {
        try
        {
            await gateway.CancelLinkAsync(orderCode, "Payment was not started");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The payment link of order {OrderCode} could not be cancelled", orderCode);
        }
    }

    private string MapTicketKindToVietnamese(TicketKind kind)
    {
        return kind switch
        {
            TicketKind.Adult => "Người lớn",
            TicketKind.Child => "Trẻ em",
            TicketKind.PerGroupOfThree => "Nhóm 3 người",
            TicketKind.PerGroupOfFive => "Nhóm 5 người",
            TicketKind.PerGroupOfSeven => "Nhóm 7 người",
            TicketKind.PerGroupOfTen => "Nhóm 10 người",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
        };
    }
}