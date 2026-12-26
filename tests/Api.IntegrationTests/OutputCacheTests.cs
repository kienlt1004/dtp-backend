using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Api.IntegrationTests.Infrastructure;
using Application.Contracts.Persistence;
using Domain.Constants;
using Domain.DataModel;
using Domain.Entities;
using Domain.Enum;
using Infrastructure.Contexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

/// <summary>An answer without any query came from the cache.</summary>
[Collection(ApiCollection.Name)]
public class OutputCacheTests(ApiFixture fixture)
{
    public static TheoryData<string> Changes =>
    [
        "tour", "company", "rating", "destination", "schedule added", "schedules deleted", "company deleted",
        "image", "ticket type", "activity"
    ];

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task Every_change_is_visible_at_once(string change)
    {
        var companyId = await fixture.CreateCompanyAsync();
        var tour = await fixture.CreateTourAsync(companyId, startsInDays: change == "rating" ? -10 : 30);
        var (destinationId, stopId) = await AddDestinationAsync(tour);
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        // Sees the same as a visitor, but never from the cache. An admin also sees the commission
        using var tourist = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var visitor = fixture.CreateClient();
        string[] urls = [$"/api/tour?$filter=id eq {tour.TourId}", $"/api/tour/{tour.TourId}"];
        var before = new List<string>();
        foreach (var url in urls)
        {
            before.Add((await fixture.Queries.GetAsync(visitor, url)).Body);
            var second = await fixture.Queries.GetAsync(visitor, url);
            Assert.Empty(second.Queries);
            Assert.Equal(before[^1], second.Body);
        }

        await ChangeAsync();

        var after = new List<string>();
        foreach (var url in urls)
        {
            var answer = await fixture.Queries.GetAsync(visitor, url);
            Assert.NotEmpty(answer.Queries);
            Assert.Equal(WithoutTraceId((await fixture.Queries.GetAsync(tourist, url)).Body), WithoutTraceId(answer.Body));
            after.Add(answer.Body);
        }

        Assert.NotEqual(before, after);

        static string WithoutTraceId(string body) => Regex.Replace(body, "\"traceId\":\"[^\"]+\"", "");

        async Task ChangeAsync()
        {
            var name = $"new{Guid.NewGuid():N}";
            var day = fixture.Clock.VietnamToday.AddDays(60);
            switch (change)
            {
                case "tour":
                    await SendAsync(admin, "PUT", $"/api/tour/tourinfor/{tour.TourId}", new { title = name, img = new[] { "a.png" } });
                    break;
                case "company":
                    await SendAsync(admin, "PUT", "/api/company", new
                    {
                        id = companyId, name, email = $"{name}@example.test", phone = "0912345678", address = "1 Test Street",
                        taxCode = name[^20..], commissionRate = 5
                    });
                    break;
                case "company deleted":
                    await SendAsync(admin, "DELETE", $"/api/company/{companyId}", null);
                    break;
                case "destination":
                    await SendAsync(admin, "PUT", $"/api/destination/{destinationId}", new { name, latitude = "8", longitude = "9" });
                    break;
                case "schedule added":
                    await SendAsync(admin, "POST", $"/api/tour/addschedule/{tour.TourId}",
                        new { openDay = day, closeDay = day, scheduleFrequency = "daily" });
                    break;
                case "schedules deleted":
                    await SendAsync(admin, "PUT", $"/api/tour/closetour/{tour.TourId}", "remark");
                    break;
                case "rating":
                    var (user, customer) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
                    using (customer)
                    {
                        var bookingId = await fixture.CreateBookingAsync(user.Id, tour, BookingStatus.Completed);
                        await SendAsync(customer, "POST", "/api/tour/rating", new { tourId = tour.TourId, bookingId, star = 4, comment = name });
                    }

                    break;
                default:
                    await fixture.ExecuteInTransactionAsync(async db =>
                    {
                        db.Add(change switch
                        {
                            "image" => new ImageUrl(tour.TourId, $"{name}.png"),
                            "ticket type" => new TicketType(1, 1, TicketKind.Child, tour.TourId),
                            _ => (object)new DestinationActivity(stopId, name, TimeSpan.Zero, TimeSpan.Zero, 1)
                        });
                        await db.SaveChangesAsync();
                    });
                    break;
            }
        }
    }

    [Fact]
    public async Task Cache_is_emptied_after_the_commit_and_not_after_a_rollback()
    {
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        using var visitor = fixture.CreateClient();
        var url = $"/api/tour/{tour.TourId}";
        await fixture.Queries.GetAsync(visitor, url);
        await using var scope = fixture.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DtpDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.ExecuteAsync(async () =>
        {
            await ChangeAsync();
            throw new InvalidOperationException();
        }));
        Assert.Empty((await fixture.Queries.GetAsync(visitor, url)).Queries);

        await unitOfWork.ExecuteAsync(async () =>
        {
            await ChangeAsync();
            // Evicted now, the next visitor would store the old answer again
            Assert.Empty((await fixture.Queries.GetAsync(visitor, url)).Queries);
        });
        Assert.Contains("rolled in", (await fixture.Queries.GetAsync(visitor, url)).Body);

        async Task ChangeAsync()
        {
            var entity = await db.Tours.SingleAsync(x => x.Id == tour.TourId);
            entity.Update("rolled in", null, null, null, null, null);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Logged_in_users_neither_fill_nor_read_the_cache()
    {
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        using var user = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var visitor = fixture.CreateClient();
        using var invalidToken = fixture.CreateClient();
        invalidToken.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer invalid");
        var url = $"/api/tour/{tour.TourId}";

        foreach (var client in new[] { user, user, visitor })
            Assert.NotEmpty((await fixture.Queries.GetAsync(client, url)).Queries);
        Assert.Empty((await fixture.Queries.GetAsync(visitor, url)).Queries);
        Assert.NotEmpty((await fixture.Queries.GetAsync(user, url)).Queries);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Queries.GetAsync(invalidToken, url)).Response.StatusCode);
    }

    [Theory]
    [InlineData("/api/tour/scheduleticket/{tour}")]
    [InlineData("/api/tour/rating/{tour}")]
    [InlineData("/api/tour/schedule/{tour}")]
    [InlineData("/api/company/{company}")]
    [InlineData("/api/voucher")]
    public async Task Other_public_answers_are_not_cached(string url)
    {
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        using var visitor = fixture.CreateClient();

        for (var i = 0; i < 2; i++)
            Assert.NotEmpty((await fixture.Queries.GetAsync(visitor, url.Replace("{tour}", tour.TourId.ToString())
                .Replace("{company}", tour.CompanyId.ToString()))).Queries);
    }

    [Fact]
    public async Task Every_query_string_and_format_has_its_own_answer()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var first = await fixture.CreateTourAsync(companyId);
        var second = await fixture.CreateTourAsync(companyId);
        using var visitor = fixture.CreateClient();
        using var full = fixture.CreateClient();
        full.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json;odata.metadata=full");

        for (var i = 0; i < 2; i++)
        {
            foreach (var (tour, other) in new[] { (first, second), (second, first) })
            {
                var body = (await fixture.Queries.GetAsync(visitor, $"/api/tour?$filter=id eq {tour.TourId}")).Body;
                Assert.Contains(tour.TourId.ToString(), body);
                Assert.DoesNotContain(other.TourId.ToString(), body);
            }
        }

        Assert.NotEmpty((await fixture.Queries.GetAsync(visitor, $"/api/tour?$filter=id eq {first.TourId}&$select=id")).Queries);
        Assert.NotEmpty((await fixture.Queries.GetAsync(full, $"/api/tour?$filter=id eq {first.TourId}")).Queries);
    }

    [Fact]
    public async Task Errors_and_long_queries_are_not_cached()
    {
        using var visitor = fixture.CreateClient();
        var missing = $"/api/tour/{Guid.NewGuid()}";

        foreach (var (url, status) in new[] { (missing, HttpStatusCode.NotFound), ($"/api/tour?$filter=title eq '{new string('x', 1024)}'", HttpStatusCode.OK) })
        {
            for (var i = 0; i < 2; i++)
            {
                var answer = await fixture.Queries.GetAsync(visitor, url);
                Assert.Equal(status, answer.Response.StatusCode);
                Assert.NotEmpty(answer.Queries);
            }
        }
    }

    [Fact]
    public async Task Cached_answer_has_the_cors_header_of_its_own_request()
    {
        var settings = new Dictionary<string, string>(fixture.Settings)
        {
            ["Environment:Cors:AllowedOrigins"] = "https://one.test,https://two.test"
        };
        await using var factory = new DtpWebApplicationFactory(settings);
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });

        foreach (var origin in new[] { "https://one.test", "https://two.test", "https://evil.test", null })
        {
            var headers = origin is null ? Array.Empty<(string, string)>() : [("Origin", origin)];
            using var response = await client.SendJsonAsync("GET", $"/api/tour/{tour.TourId}", null, headers);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(origin != "https://one.test", response.Headers.Age is not null);
            Assert.Equal(origin is null or "https://evil.test" ? null : origin,
                response.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowed) ? allowed.Single() : null);
        }
    }

    [Fact]
    public async Task Without_redis_the_database_answers()
    {
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());
        using var visitor = fixture.CreateClient();
        await fixture.Queries.GetAsync(visitor, $"/api/tour/{tour.TourId}");
        await fixture.PauseRedisAsync();
        try
        {
            var watch = Stopwatch.StartNew();
            for (var i = 0; i < 5; i++)
            {
                var answer = await fixture.Queries.GetAsync(visitor, $"/api/tour/{tour.TourId}");
                Assert.Equal(HttpStatusCode.OK, answer.Response.StatusCode);
                Assert.NotEmpty(answer.Queries);
            }

            Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(4));
        }
        finally
        {
            await fixture.UnpauseRedisAsync();
        }

        // Cached again after the short break
        var wait = Stopwatch.StartNew();
        while ((await fixture.Queries.GetAsync(visitor, $"/api/tour/{tour.TourId}")).Queries.Count > 0)
        {
            Assert.True(wait.Elapsed < TimeSpan.FromSeconds(30));
            await Task.Delay(500);
        }
    }

    [Theory]
    [InlineData("created")]
    [InlineData("updated")]
    [InlineData("deleted")]
    [InlineData("granted")]
    [InlineData("tour added")]
    [InlineData("staff added")]
    public async Task Company_list_shows_every_change_at_once(string change)
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var name = $"company{Guid.NewGuid():N}";
        await SendAsync(admin, "POST", "/api/company", Company(Guid.Empty, name));
        var id = await fixture.ExecuteDbAsync(db => db.Companies.Where(x => x.Name == name).Select(x => x.Id).SingleAsync());
        var before = await GetAsync();
        Assert.Empty((await fixture.Queries.GetAsync(admin, "/api/company")).Queries);

        switch (change)
        {
            case "created": await SendAsync(admin, "POST", "/api/company", Company(Guid.Empty, name + "2")); break;
            case "updated": await SendAsync(admin, "PUT", "/api/company", Company(id, name + "2")); break;
            case "deleted": await SendAsync(admin, "DELETE", $"/api/company/{id}", null); break;
            case "granted":
                await SendAsync(admin, "PUT", "/api/company/grant", new { companyId = id, confirmUrl = "https://client.test/confirm" });
                break;
            case "tour added": await fixture.CreateTourAsync(id); break;
            case "staff added": await fixture.CreateUserAsync(ApplicationRole.MANAGER, id); break;
        }

        var after = await fixture.Queries.GetAsync(admin, "/api/company");
        Assert.Single(after.Queries);
        Assert.NotEqual(before, after.Body);

        async Task<string> GetAsync() => (await fixture.Queries.GetAsync(admin, "/api/company")).Body;

        static object Company(Guid id, string name) => new
        {
            id, name, email = $"{name}@example.test", phone = "0912345678", address = "1 Test Street", taxCode = name[^20..],
            commissionRate = 5
        };
    }

    private async Task<(Guid DestinationId, Guid StopId)> AddDestinationAsync(TestTour tour) =>
        await fixture.ExecuteDbAsync(async db =>
        {
            var destination = new Destination { Name = "Place", Latitude = "1", Longitude = "1" };
            db.Destinations.Add(destination);
            var stop = new TourDestination(tour.TourId, destination.Id, TimeSpan.Zero, TimeSpan.Zero, 1, 0);
            db.TourDestinations.Add(stop);
            await db.SaveChangesAsync();
            return (destination.Id, stop.Id);
        });

    private static async Task SendAsync(HttpClient client, string method, string url, object? body)
    {
        using var response = await client.SendJsonAsync(method, url, body);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }
}
