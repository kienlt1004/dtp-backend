using Application.Contracts.Job;
using Application.Features.Order.Commands;
using Application.Features.Payment;
using Domain.Common;
using Domain.Constants;
using Domain.Enum;
using Hangfire;
using Infrastructure.Contexts;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

public class OrderJobService(
    IBackgroundJobClient jobClient,
    DtpDbContext context,
    ILogger<OrderJobService> logger,
    BookingCancellation cancellation,
    IServiceScopeFactory scopeFactory,
    TimeProvider clock
) : IOrderJobService
{
    public void ScheduleCancelOrder(Guid bookingId)
    {
        jobClient.Schedule(() => CancelOrder(bookingId), TimeSpan.FromHours(1));
    }

    public void PaidCheck(string? jobId)
    {
        if (string.IsNullOrEmpty(jobId)) return;

        jobClient.Delete(jobId);
        logger.LogInformation("Deleted cancel order job when paid {JobId}", jobId);
    }

    [Queue(ApplicationConst.CancelOrderQueue)]
    public Task CancelOrder(Guid bookingId) => cancellation.ExpireAsync(bookingId, CancellationToken.None);

    [Queue(ApplicationConst.CompleteOrderQueue)]
    public async Task MarkToursAsCompleted()
    {
        var closedBefore = clock.GetUtcNow().ToVietnamTime().AddDays(-SettleBooking.DaysAfterEnd);
        var bookingIds = await context.TourBookings
            .Where(x => x.Status == BookingStatus.Paid && x.TourSchedule.CloseDate <= closedBefore)
            .OrderBy(x => x.CreatedAt)
            .Select(x => x.Id)
            .ToListAsync();

        var settled = 0;
        foreach (var bookingId in bookingIds)
        {
            try
            {
                // Each booking has its own transaction and context, so that a failure does not touch the others
                await using var scope = scopeFactory.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new SettleBooking(bookingId))) settled++;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Booking {BookingId} could not be settled", bookingId);
            }
        }

        logger.LogInformation("Settled {Settled} of {Count} finished bookings", settled, bookingIds.Count);
    }
}