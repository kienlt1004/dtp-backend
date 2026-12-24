using Application.Common;
using Application.Contracts.Persistence;
using Application.Extensions;
using Domain.Common;
using Domain.Enum;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Tour.Queries
{
    // DTO cho thông tin vé lịch trình của một TicketType trong một TourSchedule
    public record TicketTypeScheduleDto(
        Guid TicketTypeId,
        TicketKind TicketKind,
        decimal NetCost,
        int AvailableTicket,
        Guid TourScheduleId,
        int Capacity
    );

    // DTO nhóm theo ngày: chứa ngày và danh sách vé lịch trình trong ngày đó
    public record TicketScheduleByDayDto(
        DateOnly Day,
        List<TicketTypeScheduleDto> TicketSchedules
    );

    // Query nhận vào TourId và trả về danh sách TicketScheduleByDayDto được bọc trong ApiResponse
    public record GetListTicketScheduleByTourIDQuery(Guid TourId)
        : IRequest<ApiResponse<List<TicketScheduleByDayDto>>>;

    public class GetListTicketScheduleByTourIDQueryHandler
    : IRequestHandler<GetListTicketScheduleByTourIDQuery, ApiResponse<List<TicketScheduleByDayDto>>>
    {
        private readonly IDtpDbContext _context;
        private readonly TimeProvider _clock;

        public GetListTicketScheduleByTourIDQueryHandler(IDtpDbContext context, TimeProvider clock)
        {
            _clock = clock;
            _context = context;
        }

        public async Task<ApiResponse<List<TicketScheduleByDayDto>>> Handle(
            GetListTicketScheduleByTourIDQuery request,
            CancellationToken cancellationToken)
        {
            var tomorrow = _clock.GetUtcNow().ToVietnamTime().Date.AddDays(1);

            // 1) Tính tổng số vé đã giữ chỗ cho mỗi cặp (TourScheduleId, TicketTypeId), cùng cách đếm với lúc đặt vé
            var bookedDict = await _context.TourBookings
                .Where(b =>
    b.TourSchedule.TourId == request.TourId
    && b.TourSchedule.OpenDate.HasValue
    && b.TourSchedule.OpenDate.Value.Date >= tomorrow
)
                .CountTakenSeatsAsync(cancellationToken);

            // 2) Lấy tất cả TourScheduleTicket cần thiết (1 call)
            var tickets = await _context.TourScheduleTicket
                .Where(tst =>
                    !tst.IsDeleted &&
                    !tst.TourSchedule.IsDeleted &&
                    tst.TourSchedule.TourId == request.TourId &&
                    tst.TourSchedule.OpenDate.HasValue &&
                    tst.TourSchedule.OpenDate.Value.Date >= tomorrow)
                .Include(tst => tst.TourSchedule)  // để lấy OpenDate
                .Include(tst => tst.TicketType)    // để lấy TicketKind
                .ToListAsync(cancellationToken);

            // 3) Map về DTO
            var result = tickets
                .GroupBy(tst => DateOnly.FromDateTime(tst.TourSchedule.OpenDate!.Value.Date))
                .Select(g => new TicketScheduleByDayDto(
                    Day: g.Key,
                    TicketSchedules: g.Select(tst =>
                    {
                        // tính available = Capacity - số đã đặt, không bao giờ âm
                        tst.CalAvailableTicket(bookedDict.GetValueOrDefault((tst.TourScheduleId, tst.TicketTypeId)));

                        return new TicketTypeScheduleDto(
                            TicketTypeId: tst.TicketTypeId,
                            TicketKind: tst.TicketType.TicketKind,
                            NetCost: tst.NetCost,
                            AvailableTicket: tst.AvailableTicket,
                            TourScheduleId: tst.TourScheduleId,
                            Capacity: tst.Capacity
                        );
                    }).ToList()
                ))
                .ToList();

            return ApiResponse<List<TicketScheduleByDayDto>>
                .SuccessResult(result, "Ticket schedules retrieved successfully");
        }
    }

}
