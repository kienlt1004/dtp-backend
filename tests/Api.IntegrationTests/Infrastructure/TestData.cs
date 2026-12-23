using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Domain.Entities;
using Domain.Enum;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests.Infrastructure;

public record TestTour(Guid TourId, Guid ScheduleId, Guid TicketTypeId, Guid CompanyId);

public static class TestData
{
    /// <summary>A tour with one ticket type and one schedule. It starts in 30 days unless told otherwise.</summary>
    public static async Task<TestTour> CreateTourAsync(this ApiFixture fixture, Guid companyId, int startsInDays = 30)
    {
        var tour = new Tour($"Tour {Guid.NewGuid():N}", companyId, null, "Description", "CODE", "About", null, null);
        var ticketType = new TicketType(100_000, 1, TicketKind.Adult, tour.Id);
        var day = DateTime.Today.AddDays(startsInDays);
        var schedule = new TourSchedule(tour.Id, day, day);
        schedule.AddTicket(new TourScheduleTicket(100_000, 100, ticketType.Id, schedule.Id));
        tour.Tickets.Add(ticketType);
        tour.TourSchedules.Add(schedule);

        await fixture.ExecuteDbAsync(async db =>
        {
            db.Tours.Add(tour);
            await db.SaveChangesAsync();
        });
        return new TestTour(tour.Id, schedule.Id, ticketType.Id, companyId);
    }

    public static async Task<Guid> CreateBookingAsync(this ApiFixture fixture, string userId, TestTour tour,
        BookingStatus status)
    {
        return await fixture.ExecuteDbAsync(async db =>
        {
            var schedule = await db.TourSchedules.SingleAsync(x => x.Id == tour.ScheduleId);
            var booking = new TourBooking(userId, tour.ScheduleId, schedule, "Guest", "0912345678", "guest@example.test");
            db.TourBookings.Add(booking);
            db.Entry(booking).Property(x => x.Status).CurrentValue = status;
            await db.SaveChangesAsync();
            return booking.Id;
        });
    }

    public static Task<User> GetUserAsync(this ApiFixture fixture, string userId) =>
        fixture.ExecuteDbAsync(db => db.Users.AsNoTracking().Include(x => x.Wallet).SingleAsync(x => x.Id == userId));

    public static Task UpdateUserAsync(this ApiFixture fixture, string userId, Action<User> change) =>
        fixture.ExecuteDbAsync(async db =>
        {
            change(await db.Users.Include(x => x.Wallet).SingleAsync(x => x.Id == userId));
            await db.SaveChangesAsync();
        });

    /// <summary>Follows a confirmation link the way a client does: it decodes the query value once.</summary>
    public static async Task ConfirmAsync(this ApiFixture fixture, string confirmUrl)
    {
        using var client = fixture.CreateClient();
        using var response = await client.SendJsonAsync("POST", "/api/authentication/confirmation",
            new { confirmationToken = GetConfirmationToken(confirmUrl) });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    public static string GetConfirmationToken(string confirmUrl) =>
        QueryHelpers.ParseQuery(new Uri(confirmUrl).Query)["confirmationToken"].Single()!;

    /// <summary>Checksum of every table, to prove that a rejected request changed nothing anywhere.</summary>
    public static async Task<string> GetDatabaseStateAsync(this ApiFixture fixture) =>
        await fixture.ExecuteDbAsync(async db =>
        {
            var tables = db.Model.GetEntityTypes().Select(x => x.GetTableName()).Where(x => x != null).Distinct().Order();
            var connection = db.Database.GetDbConnection();
            await db.Database.OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CHECKSUM TABLE {string.Join(", ", tables.Select(x => $"`{x}`"))}";

            var state = new StringBuilder();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) state.AppendLine($"{reader.GetValue(0)}={reader.GetValue(1)}");
            return state.ToString();
        });

    public static async Task<HttpResponseMessage> SendJsonAsync(this HttpClient client, string method, string url,
        object? body = null, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType());
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return await client.SendAsync(request);
    }

    public static async Task<JsonElement> ReadJsonAsync(this HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }
}
