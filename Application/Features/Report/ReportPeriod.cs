using Domain.Common;
using FluentValidation;

namespace Application.Features.Report;

public interface IPeriodRequest
{
    DateOnly? From { get; }

    DateOnly? To { get; }
}

/// <summary>Calendar days in Vietnam, both included.</summary>
public record ReportPeriod(DateOnly From, DateOnly To)
{
    public DateTime StartUtc => VietnamTime.ToUtc(From.ToDateTime(TimeOnly.MinValue));

    /// <summary>The first moment that no longer belongs to the period.</summary>
    public DateTime EndUtc => VietnamTime.ToUtc(To.AddDays(1).ToDateTime(TimeOnly.MinValue));

    /// <summary>
    /// The current month, unless the request names days. With only one of them, the other is the end or the start of the
    /// same month.
    /// </summary>
    public static ReportPeriod Create(IPeriodRequest request, DateTimeOffset now)
    {
        var day = request.From ?? request.To ?? DateOnly.FromDateTime(now.ToVietnamTime());
        var firstOfMonth = new DateOnly(day.Year, day.Month, 1);
        return new ReportPeriod(request.From ?? firstOfMonth, request.To ?? firstOfMonth.AddMonths(1).AddDays(-1));
    }
}

/// <summary>Each request needs a class of its own, because generic validators are not registered.</summary>
public abstract class PeriodValidator<T> : AbstractValidator<T> where T : IPeriodRequest
{
    public const int MaxDays = 366;
    private static readonly DateOnly FirstDay = new(2000, 1, 1);
    private static readonly DateOnly LastDay = new(2999, 12, 31);

    protected PeriodValidator()
    {
        RuleFor(x => x.From).InclusiveBetween(FirstDay, LastDay).WithMessage("From date is out of range.");
        RuleFor(x => x.To).InclusiveBetween(FirstDay, LastDay).WithMessage("To date is out of range.");
        RuleFor(x => x).Must(x => !(x.From > x.To)).WithMessage("From date must not be after the to date.");
        RuleFor(x => x).Must(x => x.From is null || x.To is null || x.To.Value.DayNumber - x.From.Value.DayNumber < MaxDays)
            .WithMessage($"The period must not be longer than {MaxDays} days.");
    }
}
