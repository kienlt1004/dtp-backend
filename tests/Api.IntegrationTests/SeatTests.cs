using System.Net;
using Api.IntegrationTests.Infrastructure;
using Application.Contracts.Job;
using Domain.Constants;
using Domain.Entities;
using Domain.Enum;
using Hangfire;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class SeatTests(ApiFixture fixture)
{
    [Fact]
    public async Task Fifty_parallel_orders_cannot_oversell_ten_seats()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync(), capacity: 10);

        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => OrderAsync(client, tour)));

        Assert.Equal(10, results.Count(x => x == HttpStatusCode.Created));
        Assert.Equal(40, results.Count(x => x == HttpStatusCode.Conflict));
        Assert.Equal(10, await CountSoldAsync(tour));
    }

    [Fact]
    public async Task Order_needs_valid_tickets()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var companyId = await fixture.CreateCompanyAsync();
        var tour = await fixture.CreateTourAsync(companyId, capacity: 5, minimumQuantity: 2);
        var other = await fixture.CreateTourAsync(companyId);

        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(tour.ScheduleId));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(tour.ScheduleId, (tour.TicketTypeId, 0)));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(tour.ScheduleId, (tour.TicketTypeId, 3), (tour.TicketTypeId, -1)));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(tour.ScheduleId, (tour.TicketTypeId, 1)));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(tour.ScheduleId, (other.TicketTypeId, 1)));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(Guid.NewGuid(), (tour.TicketTypeId, 2)));
        Assert.Equal(HttpStatusCode.Conflict, await SendAsync(tour.ScheduleId, (tour.TicketTypeId, 3), (tour.TicketTypeId, 3)));
        Assert.Equal(HttpStatusCode.Conflict,
            await SendAsync(tour.ScheduleId, (tour.TicketTypeId, int.MaxValue), (tour.TicketTypeId, int.MaxValue)));
        Assert.Equal(0, await CountSoldAsync(tour));

        // Together they reach the minimum
        Assert.Equal(HttpStatusCode.Created, await SendAsync(tour.ScheduleId, (tour.TicketTypeId, 1), (tour.TicketTypeId, 1)));
        Assert.Equal(2, await CountSoldAsync(tour));

        await fixture.ExecuteDbAsync(db =>
            db.Tours.Where(x => x.Id == other.TourId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true)));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(other.ScheduleId, (other.TicketTypeId, 1)));

        async Task<HttpStatusCode> SendAsync(Guid scheduleId, params (Guid Type, int Quantity)[] tickets)
        {
            using var response = await client.SendJsonAsync("POST", "/api/order", new
            {
                tourScheduleId = scheduleId, name = "Guest", phoneNumber = "0912345678", email = "guest@example.test",
                tickets = tickets.Select(x => new { ticketTypeId = x.Type, quantity = x.Quantity })
            });
            return response.StatusCode;
        }
    }

    [Fact]
    public async Task Capacity_cannot_be_reduced_below_what_is_sold()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync(), capacity: 10);
        await client.PlaceOrderAsync(tour, 4);

        Assert.Equal(HttpStatusCode.BadRequest, await SetCapacityAsync(-1));
        Assert.Equal(HttpStatusCode.BadRequest, await SetCapacityAsync(3));
        Assert.Equal(HttpStatusCode.OK, await SetCapacityAsync(4));
        Assert.Equal(HttpStatusCode.Conflict, await OrderAsync(client, tour));

        async Task<HttpStatusCode> SetCapacityAsync(int capacity)
        {
            using var response = await admin.SendJsonAsync("PUT", $"/api/tour/scheduleticket/{tour.TourId}",
                new { ticketKindUpdates = new[] { new { ticketKind = (int)TicketKind.Adult, newAvailableTicket = capacity } } });
            return response.StatusCode;
        }
    }

    [Fact]
    public async Task Unpaid_orders_expire_and_paid_ones_stay()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync(), capacity: 3);
        var submitted = await client.PlaceOrderAsync(tour);
        var waiting = await client.PlaceOrderAsync(tour);
        await fixture.AddPendingPaymentAsync(waiting);
        var paid = await fixture.CreatePaidOrderAsync(client, tour);

        foreach (var id in new[] { submitted, waiting, paid, waiting })
        {
            await using var scope = fixture.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IOrderJobService>().CancelOrder(id);
        }

        Assert.Equal(BookingStatus.Cancelled, (await fixture.GetBookingAsync(submitted)).Status);
        Assert.Equal(BookingStatus.Cancelled, (await fixture.GetBookingAsync(waiting)).Status);
        Assert.Equal(PaymentStatus.Canceled, (await fixture.GetPaymentAsync(waiting))!.Status);
        Assert.Contains((await fixture.GetBookingAsync(waiting)).RefCode, fixture.Payments.CancelledLinks);
        Assert.Equal(BookingStatus.Paid, (await fixture.GetBookingAsync(paid)).Status);
        Assert.Equal(1, await CountSoldAsync(tour));
    }

    [Fact]
    public async Task Paying_removes_the_cancellation_job_of_that_booking_only()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        var open = await fixture.GetBookingAsync(await client.PlaceOrderAsync(tour));
        var paid = await fixture.GetBookingAsync(await client.PlaceOrderAsync(tour));
        Assert.Equal((ScheduledState.StateName, ScheduledState.StateName), (GetJobState(open), GetJobState(paid)));

        await fixture.AddPendingPaymentAsync(paid.Id);
        await fixture.PayAsync(paid.Id);

        Assert.Equal((ScheduledState.StateName, DeletedState.StateName), (GetJobState(open), GetJobState(paid)));

        string GetJobState(TourBooking booking)
        {
            using var connection = fixture.Factory.Services.GetRequiredService<JobStorage>().GetConnection();
            Assert.Equal(booking.Id, connection.GetJobData(booking.CancellationJobId).Job.Args.Single());
            return connection.GetStateData(booking.CancellationJobId).Name;
        }
    }

    [Fact]
    public async Task Added_schedule_ends_on_the_last_day_of_the_tour()
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        await fixture.ExecuteDbAsync(async db =>
        {
            var destination = new Destination { Name = "Place", Latitude = "1", Longitude = "1" };
            db.Destinations.Add(destination);
            db.TourDestinations.Add(new TourDestination(tour.TourId, destination.Id, TimeSpan.Zero, TimeSpan.Zero, 1, 0));
            db.TourDestinations.Add(new TourDestination(tour.TourId, destination.Id, TimeSpan.Zero, TimeSpan.Zero, 2, 2));
            await db.SaveChangesAsync();
        });
        var day = fixture.Clock.VietnamToday.AddDays(50);

        using var response = await admin.SendJsonAsync("POST", $"/api/tour/addschedule/{tour.TourId}",
            new { openDay = day, closeDay = day, scheduleFrequency = "daily" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(day.AddDays(2), await fixture.ExecuteDbAsync(db => db.TourSchedules
            .Where(x => x.TourId == tour.TourId && x.OpenDate == day).Select(x => x.CloseDate).SingleAsync()));
    }

    private static async Task<HttpStatusCode> OrderAsync(HttpClient client, TestTour tour, int quantity = 1)
    {
        using var response = await client.SendJsonAsync("POST", "/api/order", TestData.OrderRequest(tour, quantity));
        return response.StatusCode;
    }

    private Task<int> CountSoldAsync(TestTour tour) => fixture.ExecuteDbAsync(db => db.TourBookings
        .Where(x => x.TourScheduleId == tour.ScheduleId && x.Status != BookingStatus.Cancelled)
        .SelectMany(x => x.Tickets).SumAsync(x => x.Quantity));
}
