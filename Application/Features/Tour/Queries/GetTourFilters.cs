using Application.Common;
using Application.Contracts.Persistence;
using Application.Extensions;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Tour.Queries;

/// <summary>
/// What visitors can choose from in <see cref="SearchToursQuery"/>. Free seats are not checked, so a choice can still find nothing.
/// </summary>
public record GetTourFiltersQuery : IRequest<ApiResponse<TourFiltersResponse>>;

public record TourFiltersResponse(List<NamedItem> Destinations, List<NamedItem> Categories);

public class GetTourFiltersHandler(IDtpDbContext context)
    : IRequestHandler<GetTourFiltersQuery, ApiResponse<TourFiltersResponse>>
{
    public async Task<ApiResponse<TourFiltersResponse>> Handle(GetTourFiltersQuery request, CancellationToken cancellationToken)
    {
        var tours = context.Tours.IsDeleted(false).Where(tour => tour.Company.Licensed && !tour.Company.IsDeleted);

        var destinations = await context.Destinations.IsDeleted(false)
            .Where(destination => tours.Any(tour => tour.TourDestinations.Any(x => x.DestinationId == destination.Id)))
            .OrderBy(destination => destination.Name).ThenBy(destination => destination.Id)
            .Select(destination => new NamedItem(destination.Id, destination.Name))
            .ToListAsync(cancellationToken);
        var categories = await context.Categories.IsDeleted(false)
            .Where(category => tours.Any(tour => tour.CategoryId == category.Id))
            .OrderBy(category => category.Name).ThenBy(category => category.Id)
            .Select(category => new NamedItem(category.Id, category.Name))
            .ToListAsync(cancellationToken);

        return ApiResponse<TourFiltersResponse>.SuccessResult(new TourFiltersResponse(destinations, categories));
    }
}
