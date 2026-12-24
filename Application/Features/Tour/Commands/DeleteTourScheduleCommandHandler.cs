using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Features.Payment;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Tour.Commands
{
    // Command nhận vào TourId và khoảng thời gian cần xóa lịch trình
    public record DeleteTourSchedule(
        Guid TourId,
        DateOnly StartDay,
        DateOnly EndDay,
        string? Remark
    ) : IRequest<ApiResponse<string>>;

    public class DeleteTourScheduleHandler : IRequestHandler<DeleteTourSchedule, ApiResponse<string>>
    {
        private readonly IDtpDbContext _context;
        private readonly BookingCancellation _cancellation;
        private readonly IUserContextService _userContextService;
        public DeleteTourScheduleHandler(IDtpDbContext context, BookingCancellation cancellation,
            IUserContextService userContextService)
        {
            _userContextService = userContextService;
            _context = context;
            _cancellation = cancellation;
        }

        public async Task<ApiResponse<string>> Handle(DeleteTourSchedule request, CancellationToken cancellationToken)
        {
            if (await _context.DenyTourAccessAsync<string>(_userContextService, request.TourId, cancellationToken) is { } denied)
                return denied;

            var schedules = await _context.TourSchedules
                .Where(s => s.TourId == request.TourId
                            && s.OpenDate.HasValue
                            && s.OpenDate.Value.Date >= request.StartDay.ToDateTime(TimeOnly.MinValue)
                            && s.OpenDate.Value.Date <= request.EndDay.ToDateTime(TimeOnly.MaxValue)
                            && !s.IsDeleted)
                .Include(s => s.TourScheduleTickets)
                .ToListAsync(cancellationToken);

            if (!schedules.Any())
                return ApiResponse<string>.Failure(
                    "No tour schedules found in the given date range for the specified Tour", 404);

            // Paid bookings of a schedule that already started are kept and settled later
            await _cancellation.CancelSchedulesAsync(schedules.Select(x => x.Id).ToList(), request.Remark,
                cancellationToken);

            foreach (var schedule in schedules)
            {
                if (!schedule.IsStarted())
                {
                    foreach (var tkt in schedule.TourScheduleTickets)
                        tkt.IsDeleted = true;
                }

                schedule.IsDeleted = true;
            }

            await _context.SaveChangesAsync(cancellationToken);
            return ApiResponse<string>.SuccessResult("Tour schedules processed successfully", "OK");
        }
    }
}