namespace Domain.Entities;

public class TourSchedule : AuditEntity
{
    public Guid TourId { get; private set; }
    /// <summary>A day in Vietnam, like <see cref="CloseDate"/>.</summary>
    public DateTime? OpenDate { get; private set; }

    public DateTime? CloseDate { get; private set; }

    public double PriceChangeRate { get; private set; } = 1.0;

    public string? Remark { get; private set; }

    public virtual Tour Tour { get; private set; } = null!;
    public virtual ICollection<Feedback> Feedbacks { get; private set; } = new List<Feedback>();


    private readonly List<TourScheduleTicket> _tourScheduleTickets = new();
    public IReadOnlyCollection<TourScheduleTicket> TourScheduleTickets => _tourScheduleTickets.AsReadOnly();

    public virtual ICollection<TourBooking> TourBookings { get; private set; } = new List<TourBooking>();

    public TourSchedule()
    {
    }
    public TourSchedule(Guid tourId, DateTime startDate, DateTime endDate)
    {
        Id = Guid.NewGuid();
        TourId = tourId;
        OpenDate = startDate;
        CloseDate = endDate;
    }
    public void AddTicket(TourScheduleTicket ticket)
    {
        _tourScheduleTickets.Add(ticket);
    }
    public bool IsAvailable(DateTimeOffset now)
    {
        return _tourScheduleTickets.Sum(x => x.AvailableTicket) > 0 && !IsStarted(now);
    }
    public bool IsBeforeStartDate(int date, DateTimeOffset now)
    {
        var beforeStartDate = OpenDate?.AddDays(-date);
        if (beforeStartDate.HasValue)
            return now.ToVietnamTime() < beforeStartDate.Value;
        return false;
    }

    public bool IsAfterEndDate(int date, DateTimeOffset now)
    {
        var afterEndDate = CloseDate?.AddDays(date);
        if (afterEndDate.HasValue)
        {
            return afterEndDate.Value <= now.ToVietnamTime();
        }

        return false;
    }


    public bool IsAvailableTicket(Guid ticketTypeId)
    {
        return _tourScheduleTickets.Single(x => x.TicketTypeId == ticketTypeId).IsAvailable();
    }

    /// <summary>The ticket that can be bought on this schedule, or null when the type is not sold on it.</summary>
    public TourScheduleTicket? FindTicket(Guid ticketTypeId) =>
        _tourScheduleTickets.SingleOrDefault(x => x.TicketTypeId == ticketTypeId && !x.IsDeleted);

    public bool HasAvailableTicket(int quantity, Guid ticketTypeId)
    {
        var tourScheduleTicket = _tourScheduleTickets.Single(x => x.TicketTypeId == ticketTypeId);

        return tourScheduleTicket.HasAvailableTicket(quantity);
    }

    public decimal GetGrossCost(Guid ticketTypeId)
    {
        return _tourScheduleTickets.Single(x => x.TicketTypeId == ticketTypeId).NetCost;
    }

    public bool IsStarted(DateTimeOffset now)
    {
        return OpenDate < now.ToVietnamTime();
    }

    public bool IsCompleted(DateTimeOffset now)
    {
        return TourBookings.All(x => x.IsCompleted()) && IsStarted(now);
    }
    public bool IsCanceled()
    {
        return  IsDeleted;

    }
}