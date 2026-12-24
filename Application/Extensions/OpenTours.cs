using Application.Contracts.Persistence;
using Domain.Common;
using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Application.Extensions;

/// <summary>
/// The only definition of tours that customers can find and order: the tour is not closed, and its company is licensed and
/// not deleted. Departures and free seats are checked separately.
/// </summary>
public static class OpenTours
{
    public const string ClosedMessage = "Tour is closed";

    public static IQueryable<Tour> OpenForCustomers(this IQueryable<Tour> tours) =>
        tours.IsDeleted(false)
            .Where(tour => tour.Company.Status == CompanyStatus.Approved && !tour.Company.IsDeleted);

    /// <summary>
    /// For the start of a payment. An order whose tour is not open any more stays unpaid and expires. Money that arrives
    /// through a link from before is still accepted, and can be refunded and settled.
    /// </summary>
    public static async Task EnsureTourIsOpenAsync(this IDtpDbContext context, TourBooking order,
        CancellationToken cancellationToken)
    {
        if (!await context.Tours.OpenForCustomers().AnyAsync(x => x.Id == order.TourSchedule.TourId, cancellationToken))
            throw new ConflictException(ClosedMessage);
    }
}
