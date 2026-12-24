namespace Domain.Enum;

public static class TicketKindExtensions
{
    /// <summary>How many people one ticket is for. Capacity, quantity and price always count tickets, not people.</summary>
    public static int PeoplePerTicket(this TicketKind kind) => kind switch
    {
        TicketKind.PerGroupOfThree => 3,
        TicketKind.PerGroupOfFive => 5,
        TicketKind.PerGroupOfSeven => 7,
        TicketKind.PerGroupOfTen => 10,
        _ => 1
    };

    public static int TicketsFor(this TicketKind kind, int people) =>
        (people + kind.PeoplePerTicket() - 1) / kind.PeoplePerTicket();
}
