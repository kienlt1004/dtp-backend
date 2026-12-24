using Domain.Common;
using Domain.Enum;
using Domain.Events;
using Domain.Extensions;
using Domain.ValueObject;

namespace Domain.Entities;

public partial class TourBooking : Entity
{
    public string UserId { get; private set; }
    public string Code { get; private set; }

    public long RefCode { get; private set; }

    // Saved together with this booking, see OrderCode
    private OrderCode? _allocatedCode;

    public string Name { get; private set; }

    public string PhoneNumber { get; private set; }
    public string Email { get; private set; }
    public Guid TourScheduleId { get; private set; }

    private readonly List<Ticket> _tickets = new();
    public IReadOnlyCollection<Ticket> Tickets => _tickets.AsReadOnly();

    public string? VoucherCode { get; private set; }

    public decimal DiscountAmount { get; private set; }

    public virtual User User { get; set; } = null!;

    public decimal GrossCost
    {
        get { return _tickets.Sum(x => x.GrossCost * x.Quantity); }
    }

    public decimal NetCost() => GrossCost - DiscountAmount;


    public BookingStatus Status { get; private set; }

    public string? Remark { get; private set; }

    /// <summary>The Hangfire job that cancels this booking when it is not paid in time.</summary>
    public string? CancellationJobId { get; private set; }

    public virtual TourSchedule TourSchedule { get; set; } = null!;

    public virtual Rating? Rating { get; set; } = null!;
    public TourBooking()
    {
    }

    public TourBooking(string userId, Guid tourScheduleId, TourSchedule tourSchedule, string name, string phoneNumber,
        string email)
    {
        RenewCode();
        UserId = userId;
        TourScheduleId = tourScheduleId;
        Status = BookingStatus.Submitted;
        TourSchedule = tourSchedule;
        Name = name;
        PhoneNumber = phoneNumber;
        Email = email;
    }

    /// <summary>Use it before the first save, when another booking already has the code.</summary>
    public void RenewCode()
    {
        Code = StringExtensions.GenerateOrderCode();
        RefCode = Code.ToLong();
        _allocatedCode = new OrderCode(RefCode);
    }

    public void ExpiresWith(string cancellationJobId) => CancellationJobId = cancellationJobId;

    public void ApplyVoucher(Voucher voucher, DateTimeOffset now)
    {
        if (!voucher.IsValid(now))
        {
            throw new BadRequestException("The voucher has expired or has no uses left");
        }

        VoucherCode = voucher.Code;
        DiscountAmount = voucher.ApplyVoucherDiscount(GrossCost);
    }

    public void AddTicket(int quantity, Guid ticketTypeId, DateTimeOffset now)
    {
        if (TourSchedule.IsStarted(now))
        {
            throw new ConflictException("Tour schedule is already started");
        }

        var existedTicket = _tickets.SingleOrDefault(x => x.TourBookingId == Id
                                                          && x.TicketTypeId == ticketTypeId);

        if (quantity <= 0 || quantity > int.MaxValue - (existedTicket?.Quantity ?? 0)
                          || !TourSchedule.HasAvailableTicket(quantity + (existedTicket?.Quantity ?? 0), ticketTypeId))
        {
            throw new ConflictException("Ticket quantity is out of range");
        }

        if (existedTicket is not null)
        {
            existedTicket.AddUnit(quantity);
        }
        else
        {
            _tickets.Add(new(ticketTypeId, quantity, TourSchedule.GetGrossCost(ticketTypeId)));
        }
    }

    /// <summary>A booking that was not paid can still be cancelled after the tour started, or it would stay open forever.</summary>
    public void Cancel(DateTimeOffset now, string? remark = null)
    {
        if (TourSchedule.IsStarted(now) && Status is BookingStatus.Paid or BookingStatus.Completed)
        {
            throw new ConflictException("Tour schedule is already started");
        }
        
        if (Status == BookingStatus.Completed || Status == BookingStatus.Cancelled)
        {
            throw new ConflictException($"Can't cancel this tour booking. Status: {Status}.");
        }

        if (Status == BookingStatus.Paid)
        {
            AddOrderCancelDomainEvent();
        }

        Status = BookingStatus.Cancelled;
        Remark = remark;
    }

    public void WaitingForPayment()
    {
        if (Status != BookingStatus.Submitted)
        {
            throw new ConflictException($"Can't payment processing this tour booking. Status: {Status}.");
        }

        Status = BookingStatus.AwaitingPayment;
    }
    
    /// <summary>No payment link could be created, so the customer may try again.</summary>
    public void PaymentNotStarted()
    {
        if (Status != BookingStatus.AwaitingPayment)
        {
            throw new ConflictException($"Can't reopen this tour booking. Status: {Status}.");
        }

        Status = BookingStatus.Submitted;
    }

    public void Complete(string? remark = null)
    {
        if (Status != BookingStatus.Paid)
        {
            throw new ConflictException($"Booking wasn't paid. Status: {Status}.");
        }

        Status = BookingStatus.Completed;
        Remark = remark;
    }

    public void Purchase(string? remark = null)
    {
        if (Status != BookingStatus.AwaitingPayment)
        {
            throw new ConflictException($"Can't purchase this tour booking. Status: {Status}");
        }

        Status = BookingStatus.Paid;
        Remark = remark;
        AddOrderPaidDomainEvent();
    }

    public bool IsFreeCancellationPeriod(int day, DateTimeOffset now)
    {
        var freeCancellationPeriod = CreatedAt.AddDays(day);
        return now.UtcDateTime < freeCancellationPeriod;
    }

    public bool IsOverdue(DateTimeOffset now)
    {
        return OverBookingTime() <= now;
    }
    
    private void AddOrderPaidDomainEvent()
    {
        var orderPaid = new OrderPaid
        {
             UserId = UserId,
             OrderId = Id,
             OrderCode = Code,
             TourName = TourSchedule.Tour.Title,
             TourDate = TourSchedule.OpenDate,
             FinalCost = NetCost(),
             Email = Email,
             OrderTickets = Tickets.Select(x=> new OrderPaid.OrderedTicket()
             {
                 Code = x.Code,
                 Quantity = x.Quantity,
                 TicketKind = x.TicketType.TicketKind.ToString(),
                 GrossCost = x.GrossCost
             }).ToList()
        };
        
        AddDomainEvent(orderPaid);
    }
    
    private void AddOrderCancelDomainEvent()
    {
        var orderPaid = new OrderCanceled()
        {
            UserId = UserId,
            OrderId = Id,
            OrderCode = Code,
            TourName = TourSchedule.Tour.Title,
            TourDate = TourSchedule.OpenDate,
            FinalCost = NetCost(),
            Email = Email,
            OrderTickets = Tickets.Select(x=> new OrderCanceled.OrderedTicket()
            {
                Code = x.Code,
                Quantity = x.Quantity,
                TicketKind = x.TicketType.TicketKind.ToString(),
                GrossCost = x.GrossCost
            }).ToList()
        };
        
        AddDomainEvent(orderPaid);
    }
    public bool CanRatting(DateTimeOffset now)
    {
        return (IsPaid() && TourSchedule.IsAfterEndDate(1, now)) || IsCompleted();
    }

    public DateTimeOffset OverBookingTime() => new DateTimeOffset(CreatedAt, TimeSpan.Zero).AddHours(1);
    
    public bool IsCancelled() => Status == BookingStatus.Cancelled;
    public bool IsCompleted() => Status == BookingStatus.Completed;
    public bool IsPending() => Status == BookingStatus.AwaitingPayment;
    public bool IsPaid() => Status == BookingStatus.Paid;
    public bool IsPaymentProcessing() => Status == BookingStatus.AwaitingPayment;
}