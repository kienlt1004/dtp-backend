using Application.Contracts.Persistence;
using Application.Features.Report;
using Domain.Common;
using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Tour.Queries;

/// <summary>
/// The numbers of the income reports, added up by the database. The income of a booking is
/// <see cref="TourBooking.NetCost"/>, written out here because SQL cannot call it: change both together.
/// </summary>
public record IncomeReport(
    List<DailySalesDto> DailySales,
    List<TopTourDto> TopTours,
    List<NewestBookingDto> NewestBookings)
{
    private const int TopTourCount = 5;
    private const int NewestBookingCount = 5;

    /// <param name="bookings">Every booking the reader may see. Only paid and completed ones count as sold.</param>
    /// <param name="request">
    /// Without days, the daily sales are those of the current month and the top tours those of all time. With days, both
    /// follow them. The newest bookings never do.
    /// </param>
    public static async Task<IncomeReport> LoadAsync(IDtpDbContext context, IQueryable<TourBooking> bookings,
        IPeriodRequest request, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var period = ReportPeriod.Create(request, now);
        var (start, end) = (period.StartUtc, period.EndUtc);
        var sold = bookings.Where(x => x.Status == BookingStatus.Paid || x.Status == BookingStatus.Completed);
        var soldInPeriod = sold.Where(x => x.CreatedAt >= start && x.CreatedAt < end);
        var hasPeriod = request.From is not null || request.To is not null;

        return new IncomeReport(
            await LoadDailySalesAsync(soldInPeriod, cancellationToken),
            await LoadTopToursAsync(context, hasPeriod ? soldInPeriod : sold, cancellationToken),
            await LoadNewestBookingsAsync(bookings, cancellationToken));
    }

    /// <summary>By days in Vietnam, while CreatedAt is in UTC.</summary>
    private static async Task<List<DailySalesDto>> LoadDailySalesAsync(IQueryable<TourBooking> sold,
        CancellationToken cancellationToken)
    {
        var days = await sold
            .Select(x => new
            {
                Day = VietnamTime.FromUtc(x.CreatedAt).Date,
                TicketsSold = x.Tickets.Sum(t => t.Quantity),
                Income = x.Tickets.Sum(t => t.GrossCost * t.Quantity) - x.DiscountAmount
            })
            .GroupBy(x => x.Day)
            .Select(x => new { Day = x.Key, TicketsSold = x.Sum(b => b.TicketsSold), Income = x.Sum(b => b.Income) })
            .OrderBy(x => x.Day)
            .ToListAsync(cancellationToken);

        return days.Select(x => new DailySalesDto(DateOnly.FromDateTime(x.Day), x.TicketsSold, x.Income)).ToList();
    }

    private static Task<List<TopTourDto>> LoadTopToursAsync(IDtpDbContext context, IQueryable<TourBooking> sold,
        CancellationToken cancellationToken)
    {
        var top = sold
            .SelectMany(x => x.Tickets, (booking, ticket) => new { booking.TourSchedule.TourId, ticket.Quantity })
            .GroupBy(x => x.TourId)
            .Select(x => new { TourId = x.Key, TicketsSold = x.Sum(t => t.Quantity) })
            .OrderByDescending(x => x.TicketsSold)
            .ThenBy(x => x.TourId)
            .Take(TopTourCount);

        return top
            .Join(context.Tours, x => x.TourId, x => x.Id, (sales, tour) => new { sales.TourId, tour.Title, sales.TicketsSold })
            .OrderByDescending(x => x.TicketsSold)
            .ThenBy(x => x.TourId)
            .Select(x => new TopTourDto(x.TourId, x.Title, x.TicketsSold))
            .ToListAsync(cancellationToken);
    }

    private static Task<List<NewestBookingDto>> LoadNewestBookingsAsync(IQueryable<TourBooking> bookings,
        CancellationToken cancellationToken) =>
        bookings
            .OrderByDescending(x => x.CreatedAt)
            .Take(NewestBookingCount)
            .Select(x => new NewestBookingDto(x.Id, x.Code, x.CreatedAt, x.TourSchedule.Tour.Title,
                x.Tickets.Sum(t => t.GrossCost * t.Quantity) - x.DiscountAmount))
            .ToListAsync(cancellationToken);
}
