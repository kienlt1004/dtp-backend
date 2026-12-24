using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Extensions;
using Domain.Enum;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Tour.Commands;

/// <summary>Changes the capacity of the named ticket types on one departure: all of them, or none when one is refused.</summary>
public record UpdateScheduleCapacityCommand(Guid ScheduleId, List<TicketCapacity>? TicketCapacities)
    : IRequest<ApiResponse<ScheduleCapacityResponse>>;

/// <summary>All ticket types of the departure, also those that were not changed.</summary>
public record ScheduleCapacityResponse(Guid TourScheduleId, List<TicketCapacityResponse> Tickets);

public record TicketCapacityResponse(Guid TicketTypeId, TicketKind TicketKind, int Capacity, int TakenTicket, int AvailableTicket);

public class UpdateScheduleCapacityValidator : AbstractValidator<UpdateScheduleCapacityCommand>
{
    public UpdateScheduleCapacityValidator()
    {
        RuleFor(x => x.TicketCapacities).NotEmpty().WithMessage("At least one ticket type is required.");
        RuleFor(x => x.TicketCapacities).MustBeValidCapacities();
    }
}

public class UpdateScheduleCapacityHandler(
    IDtpDbContext context,
    IUnitOfWork unitOfWork,
    IUserContextService userService,
    TimeProvider clock,
    ILogger<UpdateScheduleCapacityHandler> logger)
    : IRequestHandler<UpdateScheduleCapacityCommand, ApiResponse<ScheduleCapacityResponse>>
{
    private const string NotFoundMessage = "Tour schedule not found";

    public Task<ApiResponse<ScheduleCapacityResponse>> Handle(UpdateScheduleCapacityCommand request,
        CancellationToken cancellationToken) =>
        unitOfWork.ExecuteAsync(() => UpdateAsync(request, cancellationToken), cancellationToken);

    private async Task<ApiResponse<ScheduleCapacityResponse>> UpdateAsync(UpdateScheduleCapacityCommand request,
        CancellationToken cancellationToken)
    {
        var schedules = context.TourSchedules.AsNoTracking().IsDeleted(false).Where(x => x.Id == request.ScheduleId);
        var tourId = await schedules.Select(x => (Guid?)x.TourId).SingleOrDefaultAsync(cancellationToken);
        if (tourId is null) return Failure(NotFoundMessage, 404);
        if (await context.DenyTourAccessAsync<ScheduleCapacityResponse>(userService, tourId.Value, cancellationToken) is { } denied)
            return denied;

        // The same lock as for an order and for deleting the schedule, so what is read from here on stays true
        await unitOfWork.LockScheduleTicketsAsync([request.ScheduleId], cancellationToken);
        var schedule = await schedules.SingleOrDefaultAsync(cancellationToken);
        if (schedule is null) return Failure(NotFoundMessage, 404);
        if (schedule.IsStarted(clock.GetUtcNow())) return Failure("Tour schedule is already started", 409);

        var tickets = await context.TourScheduleTicket.IsDeleted(false)
            .Include(x => x.TicketType)
            .Where(x => x.TourScheduleId == request.ScheduleId)
            .ToDictionaryAsync(x => x.TicketTypeId, cancellationToken);
        if (request.TicketCapacities!.Any(x => !tickets.ContainsKey(x.TicketTypeId)))
            return Failure(ScheduleCapacity.UnknownTypeMessage, 404);

        var taken = await context.TourBookings.Where(x => x.TourScheduleId == request.ScheduleId)
            .CountTakenSeatsAsync(cancellationToken);
        var tooLow = request.TicketCapacities!
            .Where(x => x.Capacity < GetTaken(x.TicketTypeId))
            .Select(x => $"{GetTaken(x.TicketTypeId)} tickets of type {tickets[x.TicketTypeId].TicketType.TicketKind} are already taken")
            .ToList();
        if (tooLow.Count > 0) return Failure(string.Join(". ", tooLow), 409, tooLow);

        var userId = userService.GetCurrentUserId();
        foreach (var (ticketTypeId, capacity) in request.TicketCapacities!)
            unitOfWork.ChangeCapacity(tickets[ticketTypeId], capacity, userId, logger);
        await context.SaveChangesAsync(cancellationToken);

        foreach (var ticket in tickets.Values) ticket.CalAvailableTicket(GetTaken(ticket.TicketTypeId));
        return ApiResponse<ScheduleCapacityResponse>.SuccessResult(
            new ScheduleCapacityResponse(request.ScheduleId, tickets.Values
                .OrderBy(x => x.TicketType.TicketKind)
                .Select(x => new TicketCapacityResponse(x.TicketTypeId, x.TicketType.TicketKind, x.Capacity,
                    GetTaken(x.TicketTypeId), x.AvailableTicket))
                .ToList()),
            "Capacity updated successfully");

        int GetTaken(Guid ticketTypeId) => taken.GetValueOrDefault((request.ScheduleId, ticketTypeId));
    }

    private static ApiResponse<ScheduleCapacityResponse> Failure(string message, int statusCode, List<string>? errors = null) =>
        ApiResponse<ScheduleCapacityResponse>.Failure(message, statusCode, errors);
}
