using System.ComponentModel.DataAnnotations;
using Application.Contracts;
using Application.Contracts.Job;
using Application.Contracts.Persistence;
using Application.Extensions;
using Application.Features.Basket.Events;
using Domain.Common;
using Domain.Entities;
using VoucherEntity = Domain.ValueObject.Voucher;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Order.Commands;

public record PlaceOrderCommand : IRequest<TourBooking>
{
    [Required] public Guid TourScheduleId { get; set; }
    [Required] public required string Name { get; set; }

    [Required] [Phone] public required string PhoneNumber { get; set; }
    [Required] [EmailAddress] public required string Email { get; set; }

    public string? VoucherCode { get; set; }

    [Required] public List<TicketRequest> Tickets { get; set; } = new();
}

public record TicketRequest
{
    [Required] public Guid TicketTypeId { get; set; }
    [Required] public int Quantity { get; set; }
}

public class PlaceOrderCommandHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    IPublisher publisher,
    IUserContextService userService,
    ITourScheduleRepository repository,
    IOrderJobService backgroundJob,
    IVoucherRepository voucherRepository,
    TimeProvider clock
    )
    : IRequestHandler<PlaceOrderCommand, TourBooking>
{
    public Task<TourBooking> Handle(PlaceOrderCommand request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(() => PlaceAsync(request, cancellationToken), cancellationToken);

    private async Task<TourBooking> PlaceAsync(PlaceOrderCommand request, CancellationToken cancellationToken)
    {
        var userId = userService.GetCurrentUserId()!;
        var tickets = SumByType(request.Tickets);

        // From here on, no other order for this schedule can be placed, so the seats counted below stay correct
        await unitOfWork.LockScheduleTicketsAsync([request.TourScheduleId], cancellationToken);
        var touSchedule = await repository.GetTourScheduleByIdAsync(request.TourScheduleId)
                          ?? throw new NotFoundException("Tour schedule not found");
        // A query of its own, because the answer contains the tour and must not get the company as well
        if (!await context.Tours.OpenForCustomers().AnyAsync(x => x.Id == touSchedule.TourId, cancellationToken))
            throw new BadRequestException(OpenTours.ClosedMessage);

        var now = clock.GetUtcNow();
        var booking = new TourBooking(userId, request.TourScheduleId, touSchedule,
            request.Name, request.PhoneNumber, request.Email);

        foreach (var (ticketTypeId, quantity) in tickets)
        {
            var ticket = touSchedule.FindTicket(ticketTypeId)
                         ?? throw new BadRequestException("Ticket type is not available on this schedule");
            if (quantity < ticket.TicketType.MinimumPurchaseQuantity)
            {
                throw new BadRequestException(
                    $"At least {ticket.TicketType.MinimumPurchaseQuantity} tickets of this type are required");
            }

            booking.AddTicket(quantity, ticketTypeId, now);
        }

        if (!string.IsNullOrWhiteSpace(request.VoucherCode))
        {
            booking.ApplyVoucher(await LockVoucherAsync(request.VoucherCode, cancellationToken), now);
        }

        while (await context.OrderCodes.AnyAsync(x => x.Code == booking.RefCode, cancellationToken))
        {
            booking.RenewCode();
        }

        context.TourBookings.Add(booking);
        await context.SaveChangesAsync(cancellationToken: cancellationToken);
        await publisher.Publish(new OrderSubmittedEvent(userId, request.TourScheduleId), cancellationToken);
        // After a rollback the job stays, but finds no booking
        booking.ExpiresWith(backgroundJob.ScheduleCancelOrder(booking.Id));
        await context.SaveChangesAsync(cancellationToken);

        return booking;
    }

    private static Dictionary<Guid, int> SumByType(List<TicketRequest> tickets)
    {
        if (tickets.Count == 0) throw new BadRequestException("At least one ticket is required");
        if (tickets.Any(x => x.Quantity <= 0)) throw new BadRequestException("Ticket quantity must be greater than zero");

        return tickets
            .GroupBy(x => x.TicketTypeId)
            .ToDictionary(x => x.Key, x => (int)Math.Min(x.Sum(ticket => (long)ticket.Quantity), int.MaxValue));
    }

    /// <summary>The uses are counted under the lock, so parallel orders cannot share the last one.</summary>
    private async Task<VoucherEntity> LockVoucherAsync(string code, CancellationToken cancellationToken)
    {
        var voucher = await voucherRepository.GetVoucherByCodeAsync(code)
                      ?? throw new BadRequestException("Voucher not found");
        await unitOfWork.LockVoucherAsync(voucher.Id, cancellationToken);

        return await voucherRepository.GetVoucherByCodeAsync(code) ?? throw new BadRequestException("Voucher not found");
    }
}