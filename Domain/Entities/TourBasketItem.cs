using Domain.DataModel;

namespace Domain.Entities;

public class TourBasketItem(Guid tourScheduleId, Guid ticketTypeId, int quantity)
{
    /// <summary>More tickets can never be ordered.</summary>
    public const int MaxQuantity = TourScheduleTicket.MaxCapacity;

    public Guid BasketId { get; private set; }
    public Guid TourScheduleId { get; private set; } = tourScheduleId;

    public TourSchedule TourSchedule { get; private set; }
    public Guid TicketTypeId { get; private set; } = ticketTypeId;
    public int Quantity { get; private set; } = quantity;

    /// <summary>
    /// The price that the customer has seen: when the item was added, or when the customer agreed to a new one. Only for
    /// telling them about a change, an order always uses the current price. Null when it is not known.
    /// </summary>
    public decimal? KnownNetCost { get; private set; }

    public bool IsPriceChanged(decimal netCost) => KnownNetCost is not null && KnownNetCost != netCost;

    public virtual Basket Basket { get; private set; }
    public void AddUnits(int quantity)
    {
        if (quantity <= 0 || quantity > MaxQuantity - Quantity)
        {
            throw new BadRequestException("Invalid units");
        }

        Quantity += quantity;
    }

    public void ChangeQuantity(int quantity)
    {
        if (quantity is <= 0 or > MaxQuantity)
        {
            throw new BadRequestException("Invalid units");
        }

        Quantity = quantity;
    }

    public void SeePrice(decimal netCost) => KnownNetCost = netCost;

    public void RemoveUnits(int quantity)
    {
        if (quantity < 0)
        {
            throw new BadRequestException("Invalid units");
        }

        Quantity -= quantity;
    }
}