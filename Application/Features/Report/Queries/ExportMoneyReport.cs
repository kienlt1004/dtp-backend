using System.Runtime.CompilerServices;
using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using Domain.Common;
using Domain.Enum;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Report.Queries;

public record ExportMoneyReport(bool WholePlatform, Guid? CompanyId, DateOnly? From, DateOnly? To)
    : IRequest<ApiResponse<CsvFile>>, IMoneyReportRequest;

public class ExportMoneyReportValidator : PeriodValidator<ExportMoneyReport>;

/// <summary>The rows behind <see cref="GetMoneySummary"/>. They are read while the file is sent, never all at once.</summary>
public class ExportMoneyReportHandler(IDtpDbContext context, IUserContextService user, TimeProvider clock)
    : IRequestHandler<ExportMoneyReport, ApiResponse<CsvFile>>
{
    private static readonly string Header = Csv.Line(
        "Mã đơn", "Tour", "Công ty", "Ngày khởi hành", "Ngày kết thúc", "Đặt lúc", "Thanh toán lúc", "Hủy lúc",
        "Tất toán lúc", "Trạng thái", "Đã thu", "Giảm giá", "Đã hoàn", "Phí hủy", "Hoa hồng", "Đã trả công ty",
        "Chưa tất toán");

    public async Task<ApiResponse<CsvFile>> Handle(ExportMoneyReport request, CancellationToken cancellationToken)
    {
        var (companyId, error) = await request.GetCompanyAsync(context, user, cancellationToken);
        if (error is not null) return ApiResponse<CsvFile>.Failure(error, 404);

        var period = ReportPeriod.Create(request, clock.GetUtcNow());
        var rows = MoneyReport.Find(context, companyId, period)
            .OrderBy(x => x.PaidAt).ThenBy(x => x.BookingId)
            .AsAsyncEnumerable();

        // Nothing from the request or a name in it, so it is safe in a header and on every file system
        return ApiResponse<CsvFile>.SuccessResult(
            new CsvFile($"bao-cao-{Csv.Day(period.From)}_{Csv.Day(period.To)}.csv", WriteAsync(rows)));
    }

    private static async IAsyncEnumerable<string> WriteAsync(IAsyncEnumerable<MoneyReportRow> rows,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // The query runs before the first line, so that an error can still be answered as one
        await using var reader = rows.GetAsyncEnumerator(cancellationToken);
        var hasRow = await reader.MoveNextAsync();

        yield return Header;
        for (; hasRow; hasRow = await reader.MoveNextAsync()) yield return Write(reader.Current);
    }

    private static string Write(MoneyReportRow row) => Csv.Line(
        Csv.Text(row.Code),
        Csv.Text(row.TourTitle),
        Csv.Text(row.CompanyName),
        Csv.Day(row.OpenDate),
        Csv.Day(row.CloseDate),
        Csv.UtcTime(row.BookedAt),
        Csv.UtcTime(row.PaidAt),
        Csv.UtcTime(row.CancelledAt),
        Csv.UtcTime(row.SettledAt),
        Csv.Text(row.Status switch
        {
            BookingStatus.Paid => "Đã thanh toán",
            BookingStatus.Completed => "Hoàn tất",
            BookingStatus.Cancelled => "Đã hủy",
            _ => row.Status.ToString()
        }),
        Csv.Number(row.Received),
        Csv.Number(row.Discount),
        Csv.Number(row.Refunded),
        Csv.Number(row.CancellationFee),
        Csv.Number(row.Commission),
        Csv.Number(row.PaidOut),
        Csv.Number(row.Unsettled));
}
