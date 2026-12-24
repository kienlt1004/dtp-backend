using System.Text;
using Application.Common;
using Application.Contracts.Persistence;
using Application.Extensions;
using Domain.Common;
using Domain.Enum;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Tour.Queries;

public enum TourSort
{
    Newest,
    PriceAscending,
    PriceDescending,
    Rating,
    SoonestDeparture
}

/// <summary>
/// Finds tours that can be booked now, by the rules of PlaceOrder. A departure matches when it satisfies the dates, the
/// people and the prices all by itself.
/// </summary>
public record SearchToursQuery : IRequest<ApiResponse<TourSearchResponse>>
{
    /// <summary>Every word has to be in the title or the name of a destination, the category or the company.</summary>
    public string? Keyword { get; init; }

    /// <summary>For the price of a departure, which is that of its cheapest bookable ticket.</summary>
    public decimal? MinPrice { get; init; }

    public decimal? MaxPrice { get; init; }

    /// <summary>First and last day of departure in Vietnam, both included.</summary>
    public DateOnly? FromDate { get; init; }

    public DateOnly? ToDate { get; init; }

    /// <summary>One kind of ticket must have room for all of them.</summary>
    public int? People { get; init; }

    /// <summary>Any of them.</summary>
    public List<Guid>? DestinationIds { get; init; }

    public List<Guid>? CategoryIds { get; init; }
    public double? MinRating { get; init; }
    public TourSort Sort { get; init; } = TourSort.Newest;
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}

public record TourSearchResponse(List<TourSearchItem> Items, int Page, int PageSize, int TotalCount, int TotalPages);

public record TourSearchItem
{
    public Guid Id { get; init; }
    public string Title { get; init; } = null!;
    public string? ThumbnailUrl { get; init; }
    public string CompanyName { get; init; } = null!;
    public NamedItem? Category { get; init; }
    public List<NamedItem> Destinations { get; init; } = [];
    public double AvgStar { get; init; }
    public int TotalRating { get; init; }

    /// <summary>The lowest price of one ticket on any matching departure, not only on the next one.</summary>
    public decimal Price { get; init; }

    public DateTime NextOpenDate { get; init; }
}

public record NamedItem(Guid Id, string Name);

public class SearchToursValidator : AbstractValidator<SearchToursQuery>
{
    public const int MaxKeywordLength = 100;
    public const int MaxKeywordWords = 10;
    public const int MaxIds = 50;
    public const int MaxPage = 100_000;
    public const int MaxPageSize = 100;
    public const int MaxPeople = 1_000;
    private static readonly DateOnly LastDay = new(9999, 1, 1);

    public SearchToursValidator()
    {
        RuleFor(x => x.Keyword)
            .MaximumLength(MaxKeywordLength).WithMessage($"Keyword must not exceed {MaxKeywordLength} characters.")
            .Must(x => SearchKeyword.GetWords(x).Count <= MaxKeywordWords)
            .WithMessage($"Keyword must not exceed {MaxKeywordWords} words.");

        RuleFor(x => x.MinPrice).GreaterThanOrEqualTo(0).WithMessage("Minimum price must not be negative.");
        RuleFor(x => x.MaxPrice).GreaterThanOrEqualTo(0).WithMessage("Maximum price must not be negative.");
        RuleFor(x => x).Must(x => !(x.MinPrice > x.MaxPrice))
            .WithMessage("Minimum price must not be higher than the maximum price.");

        RuleFor(x => x).Must(x => !(x.FromDate > x.ToDate)).WithMessage("From date must not be after the to date.");
        RuleFor(x => x.ToDate).LessThan(LastDay).WithMessage("To date is too far away.");

        RuleFor(x => x.People).InclusiveBetween(1, MaxPeople).WithMessage($"People must be between 1 and {MaxPeople}.");
        RuleFor(x => x.MinRating).InclusiveBetween(0, 5).WithMessage("Minimum rating must be between 0 and 5.");

        RuleFor(x => x.DestinationIds).Must(x => x is null || x.Count <= MaxIds)
            .WithMessage($"At most {MaxIds} destinations are allowed.");
        RuleFor(x => x.CategoryIds).Must(x => x is null || x.Count <= MaxIds)
            .WithMessage($"At most {MaxIds} categories are allowed.");

        RuleFor(x => x.Sort).IsInEnum().WithMessage("Unknown sort order.");
        RuleFor(x => x.Page).InclusiveBetween(1, MaxPage).WithMessage($"Page must be between 1 and {MaxPage}.");
        RuleFor(x => x.PageSize).InclusiveBetween(1, MaxPageSize)
            .WithMessage($"Page size must be between 1 and {MaxPageSize}.");
    }
}

public static class SearchKeyword
{
    public const string Escape = "!";

    /// <summary>
    /// Case, accents and đ need nothing here: for utf8mb4_0900_ai_ci, the collation of the columns, "đà" equals "da". But it
    /// does not find letters whose accents are characters of their own, as some keyboards send them.
    /// </summary>
    public static List<string> GetWords(string? keyword) =>
        (keyword ?? "")
        // Not a character, and Normalize fails on it
        .Replace("\uFFFE", "")
        .Normalize(NormalizationForm.FormC)
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Distinct()
        .ToList();

    /// <summary>For LIKE with <see cref="Escape"/>, so that % and _ are only characters.</summary>
    public static string ToPattern(string word) =>
        $"%{word.Replace(Escape, Escape + Escape).Replace("%", Escape + "%").Replace("_", Escape + "_")}%";
}

public class SearchToursHandler(IDtpDbContext context, TimeProvider clock)
    : IRequestHandler<SearchToursQuery, ApiResponse<TourSearchResponse>>
{
    /// <summary>One kind of ticket on one departure.</summary>
    private sealed record Offer
    {
        public Guid TourId { get; init; }
        public Guid ScheduleId { get; init; }
        public DateTime? OpenDate { get; init; }
        public decimal Price { get; init; }
    }

    public async Task<ApiResponse<TourSearchResponse>> Handle(SearchToursQuery request, CancellationToken cancellationToken)
    {
        var offers = FindOffers(request);
        var matches = FindTours(request).Where(tour => offers.Any(offer => offer.TourId == tour.Id));

        var totalCount = await matches.CountAsync(cancellationToken);
        // Only the ids: MySQL would work out everything else for all matches before it takes the page
        var tourIds = await Sort(matches, offers, request.Sort)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(tour => tour.Id)
            .ToListAsync(cancellationToken);

        var departures = await offers
            .Where(offer => tourIds.Contains(offer.TourId))
            .GroupBy(offer => offer.TourId)
            .Select(x => new { TourId = x.Key, Price = x.Min(offer => offer.Price), NextOpenDate = x.Min(offer => offer.OpenDate) })
            .ToDictionaryAsync(x => x.TourId, cancellationToken);
        var tours = await context.Tours
            .AsNoTracking()
            .AsSingleQuery()
            .Where(tour => tourIds.Contains(tour.Id))
            .Select(tour => new TourSearchItem
            {
                Id = tour.Id,
                Title = tour.Title,
                ThumbnailUrl = context.ImageUrls.Where(image => image.RefId == tour.Id)
                    .OrderBy(image => image.Id).Select(image => image.Url).FirstOrDefault(),
                CompanyName = tour.Company.Name,
                Category = tour.CategoryId == null ? null : new NamedItem(tour.Category.Id, tour.Category.Name),
                Destinations = tour.TourDestinations.OrderBy(x => x.SortOrderByDate).ThenBy(x => x.SortOrder)
                    .Select(x => new NamedItem(x.DestinationId, x.Destination.Name)).ToList(),
                AvgStar = tour.Ratings.Average(rating => (double?)rating.Star) ?? 0,
                TotalRating = tour.Ratings.Count()
            })
            .ToDictionaryAsync(tour => tour.Id, cancellationToken);

        // Without a tour whose last seats were sold between the queries
        var items = tourIds.Where(id => departures.ContainsKey(id) && tours.ContainsKey(id)).Select(id => tours[id] with
        {
            Destinations = tours[id].Destinations.Distinct().ToList(),
            Price = departures[id].Price,
            NextOpenDate = departures[id].NextOpenDate!.Value
        }).ToList();

        return ApiResponse<TourSearchResponse>.SuccessResult(new TourSearchResponse(items, request.Page, request.PageSize,
            totalCount, (int)Math.Ceiling(totalCount / (double)request.PageSize)));
    }

    /// <summary>The tickets that can be bought on matching departures, without those above the highest price.</summary>
    private IQueryable<Offer> FindOffers(SearchToursQuery request)
    {
        var people = request.People ?? 1;
        var single = TicketKind.Adult.TicketsFor(people);
        var three = TicketKind.PerGroupOfThree.TicketsFor(people);
        var five = TicketKind.PerGroupOfFive.TicketsFor(people);
        var seven = TicketKind.PerGroupOfSeven.TicketsFor(people);
        var ten = TicketKind.PerGroupOfTen.TicketsFor(people);

        // The same seats as TourScheduleRepository counts when an order is placed
        var bookable =
            from schedule in FindSchedules(request)
            join ticket in context.TourScheduleTicket.IsDeleted(false) on schedule.Id equals ticket.TourScheduleId
            join type in context.TicketTypes on ticket.TicketTypeId equals type.Id
            let needed = type.TicketKind == TicketKind.PerGroupOfThree ? three
                : type.TicketKind == TicketKind.PerGroupOfFive ? five
                : type.TicketKind == TicketKind.PerGroupOfSeven ? seven
                : type.TicketKind == TicketKind.PerGroupOfTen ? ten
                : single
            where ticket.Capacity - context.TourBookings
                      .Where(booking => booking.TourScheduleId == schedule.Id && booking.Status != BookingStatus.Cancelled)
                      .SelectMany(booking => booking.Tickets)
                      .Where(x => x.TicketTypeId == type.Id)
                      .Sum(x => x.Quantity)
                  >= (type.MinimumPurchaseQuantity > needed ? type.MinimumPurchaseQuantity : needed)
            select new Offer
            {
                TourId = schedule.TourId, ScheduleId = schedule.Id, OpenDate = schedule.OpenDate, Price = ticket.NetCost
            };

        // The price of a departure is its lowest one, so a dear ticket does not help when there is a cheap one as well
        var offers = bookable;
        if (request.MinPrice is { } minPrice)
            offers = offers.Where(offer => !bookable.Any(x => x.ScheduleId == offer.ScheduleId && x.Price < minPrice));
        if (request.MaxPrice is { } maxPrice) offers = offers.Where(offer => offer.Price <= maxPrice);

        return offers;
    }

    private IQueryable<Domain.Entities.Tour> FindTours(SearchToursQuery request)
    {
        var tours = context.Tours.AsNoTracking().IsDeleted(false)
            .Where(tour => tour.Company.Licensed && !tour.Company.IsDeleted);

        if (request.CategoryIds is { Count: > 0 } categoryIds)
            tours = tours.Where(tour => tour.CategoryId != null && categoryIds.Contains(tour.CategoryId.Value));
        if (request.DestinationIds is { Count: > 0 } destinationIds)
            tours = tours.Where(tour => tour.TourDestinations.Any(x => destinationIds.Contains(x.DestinationId)));
        if (request.MinRating is { } minRating)
            tours = tours.Where(tour => (tour.Ratings.Average(rating => (double?)rating.Star) ?? 0) >= minRating);

        foreach (var pattern in SearchKeyword.GetWords(request.Keyword).Select(SearchKeyword.ToPattern))
        {
            tours = tours.Where(tour => EF.Functions.Like(tour.Title, pattern, SearchKeyword.Escape)
                                        || EF.Functions.Like(tour.Category.Name, pattern, SearchKeyword.Escape)
                                        || EF.Functions.Like(tour.Company.Name, pattern, SearchKeyword.Escape)
                                        || tour.TourDestinations.Any(x =>
                                            EF.Functions.Like(x.Destination.Name, pattern, SearchKeyword.Escape)));
        }

        return tours;
    }

    private IQueryable<Domain.Entities.TourSchedule> FindSchedules(SearchToursQuery request)
    {
        // Not started, as in TourSchedule.IsStarted
        var now = clock.GetUtcNow().ToVietnamTime();
        var schedules = context.TourSchedules.AsNoTracking().IsDeleted(false).Where(x => x.OpenDate >= now);

        if (request.FromDate?.ToDateTime(TimeOnly.MinValue) is { } from) schedules = schedules.Where(x => x.OpenDate >= from);
        if (request.ToDate?.AddDays(1).ToDateTime(TimeOnly.MinValue) is { } end) schedules = schedules.Where(x => x.OpenDate < end);

        return schedules;
    }

    /// <summary>The id at the end makes the order unique, so no tour is on two pages or on none.</summary>
    private static IQueryable<Domain.Entities.Tour> Sort(IQueryable<Domain.Entities.Tour> tours, IQueryable<Offer> offers,
        TourSort sort) => (sort switch
    {
        TourSort.PriceAscending => tours.OrderBy(tour => offers.Where(x => x.TourId == tour.Id).Min(x => x.Price)),
        TourSort.PriceDescending => tours.OrderByDescending(tour => offers.Where(x => x.TourId == tour.Id).Min(x => x.Price)),
        TourSort.Rating => tours
            .OrderByDescending(tour => tour.Ratings.Average(rating => (double?)rating.Star) ?? 0)
            .ThenByDescending(tour => tour.Ratings.Count()),
        TourSort.SoonestDeparture => tours.OrderBy(tour => offers.Where(x => x.TourId == tour.Id).Min(x => x.OpenDate)),
        _ => tours.OrderByDescending(tour => tour.CreatedAt)
    }).ThenBy(tour => tour.Id);
}
