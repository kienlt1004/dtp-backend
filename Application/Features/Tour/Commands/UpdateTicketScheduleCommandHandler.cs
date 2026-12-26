using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Extensions;
using Domain.Entities;
using Domain.Enum;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Application.Features.Tour.Commands
{
    public record TicketKindUpdateInfo(
        TicketKind TicketKind,
        decimal? NewNetCost,
        int? NewAvailableTicket
    );

    public record UpdateTicketScheduleByTicketKindCommand(
        Guid TourId,
        List<TicketKindUpdateInfo> TicketKindUpdates,
        DateTime? StartDate,
        DateTime? EndDate
    ) : IRequest<ApiResponse<string>>;

    public class UpdateTicketScheduleByTicketKindHandler : IRequestHandler<UpdateTicketScheduleByTicketKindCommand, ApiResponse<string>>
    {
        private readonly IDtpDbContext _context;
        private readonly IUserContextService _userContextService;
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILogger<UpdateTicketScheduleByTicketKindHandler> _logger;

        public UpdateTicketScheduleByTicketKindHandler(IDtpDbContext context, IUserContextService userContextService,
            IUnitOfWork unitOfWork, ILogger<UpdateTicketScheduleByTicketKindHandler> logger)
        {
            _logger = logger;
            _context = context;
            _unitOfWork = unitOfWork;
            _userContextService = userContextService;
        }

        public Task<ApiResponse<string>> Handle(UpdateTicketScheduleByTicketKindCommand request, CancellationToken cancellationToken) =>
            _unitOfWork.ExecuteAsync(() => UpdateAsync(request, cancellationToken), cancellationToken);

        private async Task<ApiResponse<string>> UpdateAsync(UpdateTicketScheduleByTicketKindCommand request, CancellationToken cancellationToken)
        {
            if (await _context.DenyTourAccessAsync<string>(_userContextService, request.TourId, cancellationToken) is { } denied)
                return denied;

            if (request.TicketKindUpdates.Any(x => x is null))
                return ApiResponse<string>.Failure("A ticket kind update is missing");

            if (request.TicketKindUpdates.Any(x => x.NewNetCost < 0 || x.NewAvailableTicket < 0))
                return ApiResponse<string>.Failure("Price and number of tickets must not be negative");

            if (request.TicketKindUpdates.Any(x => x.NewNetCost > TicketType.MaxNetCost))
                return ApiResponse<string>.Failure($"Price must be between 0 and {TicketType.MaxNetCost}");

            // Ép _context sang DbContext để sử dụng Entry
            var dbContext = _context as DbContext;
            if (dbContext == null)
                throw new Exception("The IDtpDbContext instance is not a DbContext.");

            // Lấy các TourScheduleTicket thuộc các TourSchedule có TourId bằng request.TourId
            var query = _context.TourScheduleTicket
                .Include(tst => tst.TourSchedule)
                .Where(tst => tst.TourSchedule.TourId == request.TourId);
            if (request.StartDate.HasValue && request.EndDate.HasValue)
            {
                var start = request.StartDate.Value.Date;
                var end = request.EndDate.Value.Date;
                query = query.Where(tst => tst.TourSchedule.OpenDate >= start && tst.TourSchedule.OpenDate <= end);
            }
            // Khóa trước khi đếm vé đã bán, cùng khóa với lúc đặt vé
            var scheduleIds = await query.Select(tst => tst.TourScheduleId).Distinct().ToListAsync(cancellationToken);
            await _unitOfWork.LockScheduleTicketsAsync(scheduleIds, cancellationToken);
            var scheduleTickets = await query.ToListAsync(cancellationToken);
            if (!scheduleTickets.Any())
            {
                return ApiResponse<string>.Failure("No schedule tickets found for the specified criteria", 404);
            }

            // Tải các TicketType của tour để tra cứu theo TicketKind
            var ticketTypes = await _context.TicketTypes
                .Where(tt => tt.TourId == request.TourId)
                .ToListAsync(cancellationToken);

            var soldTickets = await _context.TourBookings
                .Where(b => scheduleIds.Contains(b.TourScheduleId))
                .CountTakenSeatsAsync(cancellationToken);
            var userId = _userContextService.GetCurrentUserId();

            // Với mỗi thông tin cập nhật của loại vé trong command, cập nhật các vé lịch trình tương ứng
            foreach (var updateInfo in request.TicketKindUpdates)
            {
                // Lấy danh sách TicketType IDs có TicketKind trùng với updateInfo
                var matchingTicketTypeIds = ticketTypes
                    .Where(tt => tt.TicketKind == updateInfo.TicketKind)
                    .Select(tt => tt.Id)
                    .Distinct()
                    .ToList();

                // Đối với mỗi vé lịch trình có TicketTypeId phù hợp, cập nhật giá và số lượng theo updateInfo
                foreach (var scheduleTicket in scheduleTickets.Where(st => matchingTicketTypeIds.Contains(st.TicketTypeId)))
                {
                    if (updateInfo.NewNetCost.HasValue)
                    {
                        dbContext.Entry(scheduleTicket).Property("NetCost").CurrentValue = updateInfo.NewNetCost.Value;
                    }
                    if (updateInfo.NewAvailableTicket.HasValue)
                    {
                        var sold = soldTickets.GetValueOrDefault((scheduleTicket.TourScheduleId, scheduleTicket.TicketTypeId));
                        if (updateInfo.NewAvailableTicket.Value < sold)
                        {
                            return ApiResponse<string>.Failure(
                                $"{sold} tickets are already sold for {scheduleTicket.TourSchedule.OpenDate:yyyy-MM-dd}");
                        }

                        _unitOfWork.ChangeCapacity(scheduleTicket, updateInfo.NewAvailableTicket.Value, userId, _logger);
                    }
                }

                foreach (var ticketType in ticketTypes.Where(tt => tt.TicketKind == updateInfo.TicketKind))
                {
                    if (updateInfo.NewNetCost.HasValue)
                    {
                        dbContext.Entry(ticketType).Property("DefaultNetCost").CurrentValue = updateInfo.NewNetCost.Value;
                    }
                }
            }

            await _context.SaveChangesAsync(cancellationToken);
            return ApiResponse<string>.SuccessResult("Ticket schedules updated successfully", "Update successful");
        }
    }
}
