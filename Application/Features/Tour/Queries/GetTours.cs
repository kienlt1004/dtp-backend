using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Dtos;
using Application.Extensions;
using Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Tour.Queries;

public record TourTemplateResponse : AuditResponse
{
    public string ThumbnailUrl { get; set; }
    public string Title { get; set; } = null!;

    public string CompanyName { get; set; }

    public string? Description { get; set; }

    public double AvgStar { get; set; }

    public int TotalRating { get; set; }

    public decimal OnlyFromCost { get; set; }
    
    /// <summary>Null for everyone except admins and members of the company.</summary>
    public double? CommissionRate { get; set; }

    public LocationFirstDestination? FirstDestination { get; set; }

    public IEnumerable<TourScheduleResponse> TourScheduleResponses { get; set; }
}

public record LocationFirstDestination
{
    public string Latitude { get; set; } = null!;

    public string Longitude { get; set; } = null!;
}

public record TourScheduleResponse
{
    public Guid Id { get; set; }
    public DateTime OpenDate { get; set; }
}

public record GetTours() : IRequest<IQueryable<TourTemplateResponse>>;

public class GetToursHandler(IDtpDbContext context, IUserContextService user) : IRequestHandler<GetTours, IQueryable<TourTemplateResponse>>
{
    public Task<IQueryable<TourTemplateResponse>> Handle(GetTours request, CancellationToken cancellationToken)
    {
        var isAdmin = user.IsAdminRole();
        var companyId = user.GetCompanyId();

        // A tour can be opened again after its company was deleted. Without the company the whole list would fail
        var tours = context.Tours.IsDeleted(false)
            .Where(tour => !tour.Company.IsDeleted)
            .Include(tour => tour.Company)
            .Include(tour => tour.TourSchedules)
            .Include(tour => tour.Ratings)
            .Include(tour => tour.Tickets)
            .Include(tour => tour.TourDestinations)
            .ThenInclude(tourDestination => tourDestination.Destination)
            .AsSingleQuery()
            .AsNoTracking()
            .Select(tour => new TourTemplateResponse()
            {
                Id = tour.Id,
                ThumbnailUrl = context.ImageUrls.Any(image => image.RefId == tour.Id)
                    ? context.ImageUrls.FirstOrDefault(image => image.RefId == tour.Id).Url
                    : null,
                Title = tour.Title,
                CompanyName = tour.Company.Name,
                Description = tour.Description,
                AvgStar = tour.Ratings.Any() ? tour.Ratings.Average(rating => rating.Star) : 0,
                TotalRating = tour.Ratings.Count(),
                // An old tour can have no ticket types. The minimum is then NULL, and the whole list would fail
                OnlyFromCost = tour.Tickets.Min(x => (decimal?)x.DefaultNetCost) ?? 0,
                IsDeleted = tour.IsDeleted,
                CreatedAt = VietnamTime.FromUtc(tour.CreatedAt),
                // As in CompanyAccess.CanAccessCompany. Here and not later, so that OData cannot filter or sort by it either
                CommissionRate = isAdmin || (companyId != null && tour.CompanyId == companyId)
                    ? tour.Company.CommissionRate
                    : null,
                TourScheduleResponses =
                    tour.TourSchedules.Select(schedule => new TourScheduleResponse
                    {
                        Id = schedule.Id,
                        OpenDate = schedule.OpenDate.HasValue ? schedule.OpenDate.Value : DateTime.MinValue
                    }),
                FirstDestination = tour.TourDestinations.OrderBy(x => x.SortOrder).Select(td =>
                    new LocationFirstDestination()
                    {
                        Latitude = td.Destination.Latitude,
                        Longitude = td.Destination.Longitude
                    }).FirstOrDefault()
            });

        return Task.FromResult(tours.AsQueryable());
    }
}