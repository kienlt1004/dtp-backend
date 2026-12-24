using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Features.Payment;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Application.Features.Tour.Commands
{
    // Command để đóng tour, client gửi TourId và optional remark
    public record CloseTourCommand(Guid TourId, string? Remark) : IRequest<ApiResponse<string>>;

    public class CloseTourHandler : IRequestHandler<CloseTourCommand, ApiResponse<string>>
    {
        private readonly IDtpDbContext _context;
        private readonly BookingCancellation _cancellation;
        private readonly IUserContextService _userContextService;

        public CloseTourHandler(IDtpDbContext context, BookingCancellation cancellation, IUserContextService userContextService)
        {
            _userContextService = userContextService;
            _context = context;
            _cancellation = cancellation;
        }

        public async Task<ApiResponse<string>> Handle(CloseTourCommand request, CancellationToken cancellationToken)
        {
            if (await _context.DenyTourAccessAsync<string>(_userContextService, request.TourId, cancellationToken) is { } denied)
                return denied;

            // 1. Lấy Tour gồm các lịch
            var tour = await _context.Tours
                .Include(t => t.TourSchedules)
                .FirstOrDefaultAsync(t => t.Id == request.TourId, cancellationToken);

            if (tour == null)
                return ApiResponse<string>.Failure("Tour not found", 404);

            if (tour.IsDeleted)
            {
                tour.IsDeleted = false;
                await _context.SaveChangesAsync(cancellationToken);
                return ApiResponse<string>.SuccessResult("Tour is opened ");
            }

            // 2. Hủy mọi booking chưa khởi hành và hoàn lại toàn bộ tiền
            await _cancellation.CancelSchedulesAsync(tour.TourSchedules.Select(x => x.Id).ToList(), request.Remark,
                cancellationToken);

            tour.IsDeleted = true;

            await _context.SaveChangesAsync(cancellationToken);
            return ApiResponse<string>.SuccessResult("Tour closed successfully", "Closed");
        }
    }
}
