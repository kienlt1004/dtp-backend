using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Application.Features.Report;

/// <summary>
/// One paid booking. The dates are always the real ones, but each amount is 0 unless it belongs to the period, so that
/// the rows add up to the summary.
/// </summary>
public record MoneyReportRow
{
    public Guid BookingId { get; init; }
    public string Code { get; init; } = null!;
    public string TourTitle { get; init; } = null!;
    public string? CompanyName { get; init; }
    public DateTime? OpenDate { get; init; }
    public DateTime? CloseDate { get; init; }
    public DateTime BookedAt { get; init; }
    public DateTime PaidAt { get; init; }
    public DateTime? CancelledAt { get; init; }
    public DateTime? SettledAt { get; init; }

    /// <summary>The current one, also when it changed after the period.</summary>
    public BookingStatus Status { get; init; }

    /// <summary>What the customer paid, by the time of the payment. Without transfers that did not pay the order.</summary>
    public decimal Received { get; init; }

    /// <summary>By the time of the payment.</summary>
    public decimal Discount { get; init; }

    /// <summary>By the time of the cancellation.</summary>
    public decimal Refunded { get; init; }

    /// <summary>The part of the price that was not refunded, by the time of the cancellation.</summary>
    public decimal CancellationFee { get; init; }

    /// <summary>By the time of the settlement.</summary>
    public decimal Commission { get; init; }

    /// <summary>What the company got, by the time of the settlement.</summary>
    public decimal PaidOut { get; init; }

    /// <summary>
    /// The price, when the booking was neither settled nor cancelled at the end of the period. It still has the
    /// commission in it, because the rate is only fixed by the settlement.
    /// </summary>
    public decimal Unsettled { get; init; }
}

/// <summary>
/// The money that bookings moved in a period, only from amounts that were recorded when it happened. The summary and the
/// export both use <see cref="Find"/>, so they cannot disagree. For any two periods in a row, the unsettled money at the
/// end is that of the end before, plus what was received, minus refunds, fees, commission and payouts.
/// </summary>
public static class MoneyReport
{
    /// <summary>The bookings whose money moved in the period, and those that were still waiting for their settlement.</summary>
    /// <param name="companyId">Null for all companies.</param>
    public static IQueryable<MoneyReportRow> Find(IDtpDbContext context, Guid? companyId, ReportPeriod period)
    {
        var start = period.StartUtc;
        var end = period.EndUtc;

        var paid =
            from payment in context.Payments
            where payment.Status == PaymentStatus.Completed || payment.Status == PaymentStatus.Refunded
            // Joined by hand: a sum over a navigation makes EF Core run the whole query a second time
            join booking in context.TourBookings on payment.BookingId equals booking.Id
            // An order that cost nothing has no transaction, and its payment was created when it was paid
            join found in context.Transactions on payment.RefTransactionCode equals found.TransactionCode into transactions
            from transaction in transactions.DefaultIfEmpty()
            join found in context.Settlements on payment.BookingId equals found.BookingId into settlements
            from settlement in settlements.DefaultIfEmpty()
            select new
            {
                Payment = payment,
                Booking = booking,
                booking.TourSchedule,
                booking.TourSchedule.Tour,
                PaidAt = (DateTime?)transaction.CreatedAt ?? payment.CreatedAt,
                SettledAt = (DateTime?)settlement.CreatedAt,
                Commission = (decimal?)settlement.CommissionAmount ?? 0,
                PaidOut = (decimal?)settlement.Amount ?? 0,
                ClosedAt = payment.CancelledAt ?? (DateTime?)settlement.CreatedAt
            };
        if (companyId is not null) paid = paid.Where(x => x.Tour.CompanyId == companyId);

        return paid
            // Deleted companies too: their bookings are still refunded and settled
            .IgnoreQueryFilters()
            .Where(x => x.PaidAt < end && (x.ClosedAt == null || x.ClosedAt >= start))
            .Select(x => new MoneyReportRow
            {
                BookingId = x.Booking.Id,
                Code = x.Booking.Code,
                TourTitle = x.Tour.Title,
                CompanyName = x.Tour.Company.Name,
                OpenDate = x.TourSchedule.OpenDate,
                CloseDate = x.TourSchedule.CloseDate,
                BookedAt = x.Booking.CreatedAt,
                PaidAt = x.PaidAt,
                CancelledAt = x.Payment.CancelledAt,
                SettledAt = x.SettledAt,
                Status = x.Booking.Status,
                Received = x.PaidAt >= start ? x.Payment.NetCost : 0,
                Discount = x.PaidAt >= start ? x.Booking.DiscountAmount : 0,
                Refunded = x.Payment.CancelledAt >= start && x.Payment.CancelledAt < end ? x.Payment.RefundedAmount : 0,
                CancellationFee = x.Payment.CancelledAt >= start && x.Payment.CancelledAt < end
                    ? x.Payment.NetCost - x.Payment.RefundedAmount
                    : 0,
                Commission = x.SettledAt >= start && x.SettledAt < end ? x.Commission : 0,
                PaidOut = x.SettledAt >= start && x.SettledAt < end ? x.PaidOut : 0,
                Unsettled = x.ClosedAt == null || x.ClosedAt >= end ? x.Payment.NetCost : 0
            });
    }
}

/// <summary>Whose money the reader wants to see.</summary>
public interface IMoneyReportRequest : IPeriodRequest, IRestrictedRequest
{
    /// <summary>For admins only. Otherwise the report is about the company of the reader.</summary>
    bool WholePlatform { get; }

    /// <summary>Limits the report of the whole platform to one company, and is ignored without it.</summary>
    Guid? CompanyId { get; }

    bool IRestrictedRequest.IsAllowedFor(IUserContextService user) => !WholePlatform || user.IsAdminRole();
}

public static class MoneyReportAccess
{
    /// <summary>The company of the report, null for all of them, or the error to answer with.</summary>
    public static async Task<(Guid? CompanyId, string? Error)> GetCompanyAsync(this IMoneyReportRequest request,
        IDtpDbContext context, IUserContextService user, CancellationToken cancellationToken)
    {
        if (!request.WholePlatform)
        {
            return user.GetCompanyId() is { } own ? (own, null) : (null, "Operator is not associated with any company");
        }

        if (request.CompanyId is null) return (null, null);

        var exists = await context.Companies.IgnoreQueryFilters().AnyAsync(x => x.Id == request.CompanyId, cancellationToken);
        return exists ? (request.CompanyId, null) : (null, "Company not found");
    }
}
