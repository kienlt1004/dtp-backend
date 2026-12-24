using Application.Common;
using Application.Contracts.Persistence;
using Application.Features.Report;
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

    // Query: khoảng ngày tùy chọn, admin phân tích toàn hệ thống
    public record GetAdminIncomeAnalysisQuery(DateOnly? From = null, DateOnly? To = null)
        : IRequest<ApiResponse<AdminIncomeAnalysisResponse>>, IPeriodRequest;

    public class GetAdminIncomeAnalysisQueryValidator : PeriodValidator<GetAdminIncomeAnalysisQuery>;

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
                var report = await IncomeReport.LoadAsync(_context, _context.TourBookings, request, _clock.GetUtcNow(), cancellationToken);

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
