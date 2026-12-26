namespace Domain.Entities;

public class Basket
{
    public Guid Id { get; private set; }
    public string UserId { get; private set; }
    private readonly List<TourBasketItem> items = new();
    public IReadOnlyCollection<TourBasketItem> Items => items.AsReadOnly();

    public TourBasketItem? FindItem(Guid tourScheduleId, Guid ticketTypeId) =>
        items.SingleOrDefault(x => x.TourScheduleId == tourScheduleId && x.TicketTypeId == ticketTypeId);

    /// <param name="netCost">The current price, which the customer has seen when adding the item.</param>
    public void AddItem(Guid tourScheduleId, Guid ticketTypeId, int units, decimal netCost)
    {
        var item = FindItem(tourScheduleId, ticketTypeId);
        if (item is null)
        {
            item = new TourBasketItem(tourScheduleId, ticketTypeId, 0);
            items.Add(item);
        }

        item.AddUnits(units);
        item.SeePrice(netCost);
    }

    public void DeleteItem(TourBasketItem item) => items.Remove(item);

    public void DeleteItem(Guid tourScheduleId)
    {
        items.RemoveAll(x => x.TourScheduleId == tourScheduleId);
    }

    public void EmptyBasket()
    {
        items.Clear();
    }
}