using Application.Contracts.Persistence;
using Domain.Entities;
using FluentValidation;
using Microsoft.Extensions.Logging;

namespace Application.Features.Tour;

/// <summary>How many tickets of one type can be sold on a departure.</summary>
public record TicketCapacity(Guid TicketTypeId, int Capacity);

public static class ScheduleCapacity
{
    public static readonly string RangeMessage = $"Capacity must be between 1 and {TourScheduleTicket.MaxCapacity}.";
    public const string UnknownTypeMessage = "Ticket type not found";

    public static bool IsValid(int capacity) => capacity is >= 1 and <= TourScheduleTicket.MaxCapacity;

    public static void MustBeValidCapacity<T>(this IRuleBuilder<T, int?> rule) =>
        rule.Must(x => x is null || IsValid(x.Value)).WithMessage(RangeMessage);

    public static void MustBeValidCapacities<T>(this IRuleBuilder<T, List<TicketCapacity>?> rule) => rule
        .Must(x => x is null || x.All(ticket => ticket is not null && IsValid(ticket.Capacity)))
        .WithMessage(RangeMessage)
        .Must(x => x is null || x.Select(ticket => ticket?.TicketTypeId).Distinct().Count() == x.Count)
        .WithMessage("Each ticket type can be named only once.");

    /// <summary>
    /// Sets the capacity and logs who changed it. The caller has locked the tickets of the schedule and compared the
    /// capacity with the taken seats.
    /// </summary>
    public static void ChangeCapacity(this IUnitOfWork unitOfWork, TourScheduleTicket ticket, int capacity,
        string? userId, ILogger logger)
    {
        var (scheduleId, ticketTypeId, old) = (ticket.TourScheduleId, ticket.TicketTypeId, ticket.Capacity);
        if (old == capacity) return;

        ticket.ChangeCapacity(capacity);
        unitOfWork.AfterCommit(() =>
        {
            logger.LogInformation(
                "User {UserId} changed the capacity of ticket type {TicketTypeId} on schedule {ScheduleId} from {OldCapacity} to {NewCapacity}",
                userId, ticketTypeId, scheduleId, old, capacity);
            return Task.CompletedTask;
        });
    }
}
