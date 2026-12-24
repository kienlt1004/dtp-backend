using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Features.Report;
using MediatR;
using Microsoft.Extensions.Logging;


namespace Application.Features.Tour.Queries
{
    // DTO cho dữ liệu biểu đồ số vé bán ra và doanh thu theo ngày
    public record DailySalesDto(
        DateOnly Date,
        int TicketsSold,
        decimal TotalIncome
    );

    // DTO cho thông tin top tour: id, tiêu đề và tổng số vé đã bán
    public record TopTourDto(
        Guid TourId,
        string TourTitle,
        int TicketsSold
    );

    // DTO cho 5 booking mới nhất: id, mã đặt, ngày đặt, tên tour và tổng chi phí
    public record NewestBookingDto(
        Guid BookingId,
        string BookingCode,
        DateTime CreatedAt,
        string TourTitle,
        decimal TotalCost
    );

    // DTO tổng hợp kết quả analysis
    public record OperatorIncomeAnalysisResponse(
        List<DailySalesDto> DailySales,
        List<TopTourDto> TopTours,
        List<NewestBookingDto> NewestBookings
    );

    // Query: khoảng ngày tùy chọn, CompanyId sẽ được lấy từ context (IUserContextService)
    public record GetOperatorIncomeAnalysisQuery(DateOnly? From = null, DateOnly? To = null)
        : IRequest<ApiResponse<OperatorIncomeAnalysisResponse>>, IPeriodRequest;

    public class GetOperatorIncomeAnalysisQueryValidator : PeriodValidator<GetOperatorIncomeAnalysisQuery>;

    public class GetOperatorIncomeAnalysisQueryHandler : IRequestHandler<GetOperatorIncomeAnalysisQuery, ApiResponse<OperatorIncomeAnalysisResponse>>
    {
        private readonly IDtpDbContext _context;
        private readonly TimeProvider _clock;
        private readonly IUserContextService _userContextService;

        private readonly ILogger<GetOperatorIncomeAnalysisQueryHandler> _logger;

        public GetOperatorIncomeAnalysisQueryHandler(IDtpDbContext context, IUserContextService userContextService,
            ILogger<GetOperatorIncomeAnalysisQueryHandler> logger, TimeProvider clock)
        {
            _clock = clock;
            _logger = logger;
            _context = context;
            _userContextService = userContextService;
        }

        public async Task<ApiResponse<OperatorIncomeAnalysisResponse>> Handle(GetOperatorIncomeAnalysisQuery request, CancellationToken cancellationToken)
        {
            try
            {
                // Lấy CompanyId của operator từ dịch vụ ngữ cảnh
                var companyId = _userContextService.GetCompanyId();
                if (!companyId.HasValue || companyId.Value == Guid.Empty)
                    return ApiResponse<OperatorIncomeAnalysisResponse>.Failure("Operator is not associated with any company", 404);

                var bookings = _context.TourBookings.Where(tb => tb.TourSchedule.Tour.CompanyId == companyId.Value);
                var report = await IncomeReport.LoadAsync(_context, bookings, request, _clock.GetUtcNow(), cancellationToken);

                var responseDto = new OperatorIncomeAnalysisResponse(
                    DailySales: report.DailySales,
                    TopTours: report.TopTours,
                    NewestBookings: report.NewestBookings
                );

                return ApiResponse<OperatorIncomeAnalysisResponse>.SuccessResult(responseDto, "Operator income analysis retrieved successfully");
            }
            catch (Exception ex)
            {
                return ApiResponse<OperatorIncomeAnalysisResponse>.FromException(ex, _logger);
            }
        }
    }
}
