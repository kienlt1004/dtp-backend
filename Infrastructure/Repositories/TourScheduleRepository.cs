using Application.Contracts.Persistence;
using Application.Extensions;
using Domain.Entities;
using Infrastructure.Contexts;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Repositories;

public class TourScheduleRepository(DtpDbContext context) : ITourScheduleRepository
{
    public Task<IEnumerable<TourSchedule>> GetAllTourSchedulesAsync()
    {
        return (Task<IEnumerable<TourSchedule>>)Task.CompletedTask;
    }

    public async Task<TourSchedule?> GetTourScheduleByIdAsync(Guid tourScheduleId)
    {
        var tourSchedule = await context.TourSchedules
            .Include(x => x.Tour)
            .Include(x => x.TourScheduleTickets)
            .ThenInclude(x=> x.TicketType)
            .AsSplitQuery()
            .IsDeleted(false).SingleOrDefaultAsync(t => t.Id == tourScheduleId);

        if (tourSchedule is not null)
        {
            await CountAvailableTicketsAsync([tourSchedule]);
        }

        return tourSchedule;
    }

    public Task<IEnumerable<TourSchedule>> GetTourSchedulesByTourIdAsync(Guid tourId)
    {
        return (Task<IEnumerable<TourSchedule>>)Task.CompletedTask;
    }

    public async Task<IEnumerable<TourSchedule>> GetTourSchedulesByRange(List<Guid> tourScheduleIds)
    {
        var tourSchedule = await context.TourSchedules
            .Include(x => x.Tour)
            .Include(x => x.TourScheduleTickets)
            .ThenInclude(x => x.TicketType)
            .AsSplitQuery()
            .IsDeleted(false).Where(t => tourScheduleIds.Contains(t.Id)).ToListAsync();

        await CountAvailableTicketsAsync(tourSchedule);
        return tourSchedule;
    }

    private async Task CountAvailableTicketsAsync(List<TourSchedule> tourSchedules)
    {
        var scheduleIds = tourSchedules.Select(x => x.Id).ToList();
        var taken = await context.TourBookings.Where(x => scheduleIds.Contains(x.TourScheduleId)).CountTakenSeatsAsync();

        foreach (var ticket in tourSchedules.SelectMany(x => x.TourScheduleTickets))
        {
            ticket.CalAvailableTicket(taken.GetValueOrDefault((ticket.TourScheduleId, ticket.TicketTypeId)));
        }
    }
}