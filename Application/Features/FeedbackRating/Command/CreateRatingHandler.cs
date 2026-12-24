using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using Domain.DataModel;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Rating.Commands
{
    public record RatingResponse(
        Guid Id,
        Guid BookingId,
        Guid TourId,
        int Star,
        string Comment
    );
    
    public record CreateRatingCommand(
        Guid TourId,
        Guid BookingId,
        int Star,
        string Comment,
        Guid? TourScheduleId,
        List<string>? Images = null
    ) : IRequest<ApiResponse<RatingResponse>>;

    public class CreateRatingHandler : IRequestHandler<CreateRatingCommand, ApiResponse<RatingResponse>>
    {
        private readonly IDtpDbContext _context;
        private readonly IUserContextService _userContextService;
        private readonly TimeProvider _clock;

        public CreateRatingHandler(IDtpDbContext context, IUserContextService userContext, TimeProvider clock)
        {
            _clock = clock;
            _context = context;
            _userContextService = userContext;
        }

        public async Task<ApiResponse<RatingResponse>> Handle(CreateRatingCommand request, CancellationToken cancellationToken)
        {
            var userId = _userContextService.GetCurrentUserId();
            if (string.IsNullOrEmpty(userId))
                return ApiResponse<RatingResponse>.Failure("User is not authenticated", 401);

            if (request.Star is < 1 or > 5)
                return ApiResponse<RatingResponse>.Failure("Star must be between 1 and 5", 400);

            var booking = await _context.TourBookings
                .Include(b => b.TourSchedule)
                .AsNoTracking()
                .FirstOrDefaultAsync(b => b.Id == request.BookingId && b.UserId == userId, cancellationToken);

            if (booking is null)
                return ApiResponse<RatingResponse>.Failure("Booking not found", 404);

            if (booking.TourSchedule.TourId != request.TourId)
                return ApiResponse<RatingResponse>.Failure("The booking is for another tour", 400);

            if (!booking.CanRatting(_clock.GetUtcNow()))
                return ApiResponse<RatingResponse>.Failure("This booking cannot be rated yet", 400);

            var existingRating =  _context.Ratings.Any(rating => rating.TourBookingId == request.BookingId);

            if (existingRating)
                return ApiResponse<RatingResponse>.Failure("You have already rated this tour", 400);

            var rating = new Domain.Entities.Rating
            {
                Id = Guid.NewGuid(), 
                TourId = request.TourId,
                UserId = userId,
                TourBookingId = request.BookingId,
                Star = request.Star,
                Comment = request.Comment,
            };
            foreach (var image in request.Images ?? new List<string>())
            {
                _context.ImageUrls.Add(new ImageUrl(rating.Id,image));
            }
            _context.Ratings.Add(rating);
            await _context.SaveChangesAsync(cancellationToken);

            // Tạo DTO trả về
            var responseDto = new RatingResponse(
                Id: rating.Id,
                TourId: rating.TourId,
                BookingId: rating.TourBookingId,
                Star: rating.Star,
                Comment: rating.Comment
                );

            return ApiResponse<RatingResponse>.SuccessResult(responseDto, "Rating created successfully");
        }
    }
}