using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Report.Queries;

public record GetMoneySummary(bool WholePlatform, Guid? CompanyId, DateOnly? From, DateOnly? To)
    : IRequest<ApiResponse<MoneySummaryResponse>>, IMoneyReportRequest;

/// <summary>The sums of <see cref="MoneyReportRow"/>, which says what each of them counts.</summary>
public record MoneySummaryResponse
{
    public DateOnly From { get; init; }
    public DateOnly To { get; init; }

    /// <summary>Null for the whole platform.</summary>
    public Guid? CompanyId { get; init; }

    public decimal Received { get; init; }
    public decimal Discounts { get; init; }
    public decimal Refunded { get; init; }
    public decimal CancellationFees { get; init; }
    public decimal Commission { get; init; }
    public decimal PaidOut { get; init; }
    public decimal Unsettled { get; init; }
}

public class GetMoneySummaryValidator : PeriodValidator<GetMoneySummary>;

public class GetMoneySummaryHandler(IDtpDbContext context, IUserContextService user, TimeProvider clock)
    : IRequestHandler<GetMoneySummary, ApiResponse<MoneySummaryResponse>>
{
    public async Task<ApiResponse<MoneySummaryResponse>> Handle(GetMoneySummary request, CancellationToken cancellationToken)
    {
        var (companyId, error) = await request.GetCompanyAsync(context, user, cancellationToken);
        if (error is not null) return ApiResponse<MoneySummaryResponse>.Failure(error, 404);

        var period = ReportPeriod.Create(request, clock.GetUtcNow());
        var sums = await MoneyReport.Find(context, companyId, period)
            .GroupBy(x => 1)
            .Select(x => new MoneySummaryResponse
            {
                Received = x.Sum(row => row.Received),
                Discounts = x.Sum(row => row.Discount),
                Refunded = x.Sum(row => row.Refunded),
                CancellationFees = x.Sum(row => row.CancellationFee),
                Commission = x.Sum(row => row.Commission),
                PaidOut = x.Sum(row => row.PaidOut),
                Unsettled = x.Sum(row => row.Unsettled)
            })
            .FirstOrDefaultAsync(cancellationToken) ?? new MoneySummaryResponse();

        return ApiResponse<MoneySummaryResponse>.SuccessResult(
            sums with { From = period.From, To = period.To, CompanyId = companyId });
    }
}
