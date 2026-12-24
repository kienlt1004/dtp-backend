using Domain.DataModel;

namespace Domain.Entities;

public class TourScheduleTicket : SoftDeleteEntity
{
    /// <summary>For requests that name no capacity.</summary>
    public const int DefaultCapacity = 100;

    public const int MaxCapacity = 10_000;

    public decimal NetCost { get; private set; }

    public int AvailableTicket { get; private set; }

    public int Capacity { get; private set; }
    public Guid TicketTypeId { get; private set; }
    public TicketType TicketType { get; private set; } = null!;
    public Guid TourScheduleId { get; private set; }
    public TourSchedule TourSchedule { get; private set; } = null!;

    public bool IsAvailable() => AvailableTicket > 0;
    public bool HasAvailableTicket(int quantity) => AvailableTicket >= quantity;

    public TourScheduleTicket(decimal netCost, int capacity, 
        Guid ticketTypeId, Guid tourScheduleId, bool isDeleted = false)
    {
        NetCost = netCost;
        Capacity = capacity;
        TicketTypeId = ticketTypeId;
        TourScheduleId = tourScheduleId;
        AvailableTicket = Capacity;
        IsDeleted = isDeleted;
    }

    /// <summary>Never below zero, even if more was sold than there is room for.</summary>
    public void CalAvailableTicket(int orderedTickets)
    {
        AvailableTicket = Math.Max(0, Capacity - orderedTickets);
    }

    public void ChangeCapacity(int capacity)
    {
        Capacity = capacity;
    }
}