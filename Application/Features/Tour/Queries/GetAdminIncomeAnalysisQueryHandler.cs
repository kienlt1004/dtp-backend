using Application.Common;
using Application.Contracts.Persistence;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application.Features.Tour.Queries
{
   

    // DTO tổng hợp kết quả phân tích cho Admin
    public record AdminIncomeAnalysisResponse(
        List<DailySalesDto> DailySales,
        List<TopTourDto> TopTours,
        List<NewestBookingDto> NewestBookings
    );

    // Query không cần tham số vì admin phân tích toàn hệ thống
    public record GetAdminIncomeAnalysisQuery() : IRequest<ApiResponse<AdminIncomeAnalysisResponse>>;

    public class GetAdminIncomeAnalysisQueryHandler : IRequestHandler<GetAdminIncomeAnalysisQuery, ApiResponse<AdminIncomeAnalysisResponse>>
    {
        private readonly IDtpDbContext _context;
        private readonly TimeProvider _clock;
        private readonly ILogger<GetAdminIncomeAnalysisQueryHandler> _logger;

        public GetAdminIncomeAnalysisQueryHandler(IDtpDbContext context,
            ILogger<GetAdminIncomeAnalysisQueryHandler> logger, TimeProvider clock)
        {
            _clock = clock;
            _logger = logger;
            _context = context;
        }

        public async Task<ApiResponse<AdminIncomeAnalysisResponse>> Handle(GetAdminIncomeAnalysisQuery request, CancellationToken cancellationToken)
        {
            try
            {
                var report = await IncomeReport.LoadAsync(_context, _context.TourBookings, _clock.GetUtcNow(), cancellationToken);

                var responseDto = new AdminIncomeAnalysisResponse(
                    DailySales: report.DailySales,
                    TopTours: report.TopTours,
                    NewestBookings: report.NewestBookings
                );

                return ApiResponse<AdminIncomeAnalysisResponse>.SuccessResult(responseDto, "Admin income analysis retrieved successfully");
            }
            catch (Exception ex)
            {
                return ApiResponse<AdminIncomeAnalysisResponse>.FromException(ex, _logger);
            }
        }
    }
}
