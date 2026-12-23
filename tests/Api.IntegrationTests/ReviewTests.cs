using System.Net;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class ReviewTests(ApiFixture fixture)
{
    [Fact]
    public async Task Rating_needs_an_own_finished_booking_of_that_tour()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var upcoming = await fixture.CreateTourAsync(companyId);
        var finished = await fixture.CreateTourAsync(companyId, startsInDays: -10);
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var other = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var booking = await fixture.CreateBookingAsync(user.Id, finished, BookingStatus.Paid);
        var early = await fixture.CreateBookingAsync(user.Id, upcoming, BookingStatus.Paid);
        var cancelled = await fixture.CreateBookingAsync(user.Id, finished, BookingStatus.Cancelled);
        var foreign = await fixture.CreateBookingAsync(other.Id, finished, BookingStatus.Completed);
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.BadRequest, await RateAsync(client, finished.TourId, booking, 0));
        Assert.Equal(HttpStatusCode.BadRequest, await RateAsync(client, finished.TourId, booking, 6));
        Assert.Equal(HttpStatusCode.BadRequest, await RateAsync(client, upcoming.TourId, booking, 5));
        Assert.Equal(HttpStatusCode.BadRequest, await RateAsync(client, upcoming.TourId, early, 5));
        Assert.Equal(HttpStatusCode.BadRequest, await RateAsync(client, finished.TourId, cancelled, 5));
        Assert.Equal(HttpStatusCode.NotFound, await RateAsync(client, finished.TourId, foreign, 5));
        Assert.Equal(HttpStatusCode.NotFound, await RateAsync(client, finished.TourId, Guid.NewGuid(), 5));
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        Assert.Equal(HttpStatusCode.OK, await RateAsync(client, finished.TourId, booking, 5));
        Assert.Equal(HttpStatusCode.BadRequest, await RateAsync(client, finished.TourId, booking, 5));

        using var anonymous = fixture.CreateClient();
        using var response = await anonymous.GetAsync($"/api/tour/rating/{finished.TourId}");
        var rating = Assert.Single((await response.ReadJsonAsync()).GetProperty("data").EnumerateArray());
        Assert.Equal("", rating.GetProperty("userEmail").GetString());
        Assert.DoesNotContain(user.Email, rating.ToString());
    }

    [Fact]
    public async Task Feedback_needs_a_paid_booking_and_is_visible_to_the_company()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var tour = await fixture.CreateTourAsync(companyId);
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        await fixture.CreateBookingAsync(user.Id, tour, BookingStatus.Cancelled);
        await fixture.CreateBookingAsync(user.Id, tour, BookingStatus.Submitted);
        var text = $"feedback {Guid.NewGuid():N}";

        Assert.Equal(HttpStatusCode.Forbidden, await GiveFeedbackAsync(client, tour.ScheduleId, text));
        Assert.False(await fixture.ExecuteDbAsync(db => db.Feedbacks.AnyAsync(x => x.TourScheduleId == tour.ScheduleId)));

        await fixture.CreateBookingAsync(user.Id, tour, BookingStatus.Paid);
        Assert.Equal(HttpStatusCode.OK, await GiveFeedbackAsync(client, tour.ScheduleId, text));

        var otherCompanyId = await fixture.CreateCompanyAsync();
        Assert.Contains(text, await GetFeedbackAsync(ApplicationRole.OPERATOR, companyId));
        Assert.Contains(text, await GetFeedbackAsync(ApplicationRole.MANAGER, companyId));
        Assert.Contains(text, await GetFeedbackAsync(ApplicationRole.ADMIN, null));
        Assert.DoesNotContain(text, await GetFeedbackAsync(ApplicationRole.OPERATOR, otherCompanyId));
        Assert.DoesNotContain(text, await GetFeedbackAsync(ApplicationRole.MANAGER, otherCompanyId));
        Assert.DoesNotContain(text, await GetFeedbackAsync(ApplicationRole.MANAGER, null));
    }

    private async Task<string> GetFeedbackAsync(string role, Guid? companyId)
    {
        using var client = (await fixture.CreateLoggedInUserAsync(role, companyId)).Client;
        using var response = await client.GetAsync("/api/tour/feedback");
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<HttpStatusCode> RateAsync(HttpClient client, Guid tourId, Guid bookingId, int star)
    {
        using var response = await client.SendJsonAsync("POST", "/api/tour/rating",
            new { tourId, bookingId, star, comment = "Comment" });
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> GiveFeedbackAsync(HttpClient client, Guid tourScheduleId, string description)
    {
        using var response = await client.SendJsonAsync("POST", "/api/tour/feedback", new { tourScheduleId, description });
        return response.StatusCode;
    }
}
