using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Application.Extensions;

/// <summary>
/// The only definition of taken seats: every booking holds its seats until it is cancelled, also while it is not paid.
/// Everything that sells, shows or limits seats uses it. The number is always counted and never stored, so it cannot be
/// wrong after a booking changed its status.
/// </summary>
public static class TakenSeats
{
    public static IQueryable<TourBooking> HoldingSeats(this IQueryable<TourBooking> bookings) =>
        bookings.Where(x => x.Status != BookingStatus.Cancelled);

    /// <summary>
    /// The taken seats of the given bookings. A ticket without any is missing. To decide something with it, lock the
    /// tickets of the schedule first.
    /// </summary>
    public static async Task<Dictionary<(Guid ScheduleId, Guid TicketTypeId), int>> CountTakenSeatsAsync(
        this IQueryable<TourBooking> bookings, CancellationToken cancellationToken = default) =>
        (await bookings.HoldingSeats()
            .SelectMany(x => x.Tickets, (booking, ticket) => new { booking.TourScheduleId, ticket.TicketTypeId, ticket.Quantity })
            .GroupBy(x => new { x.TourScheduleId, x.TicketTypeId })
            .Select(x => new { x.Key.TourScheduleId, x.Key.TicketTypeId, Quantity = x.Sum(ticket => ticket.Quantity) })
            .ToListAsync(cancellationToken))
        .ToDictionary(x => (x.TourScheduleId, x.TicketTypeId), x => x.Quantity);
}
