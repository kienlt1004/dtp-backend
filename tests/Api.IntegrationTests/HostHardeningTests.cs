using System.Net;
using Api.IntegrationTests.Infrastructure;
using Application.Common;
using Application.Dtos;
using Application.Features.Tour.Commands;
using Domain.Common;
using Domain.Constants;
using Infrastructure.Common.Settings;
using Infrastructure.Services;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class HostHardeningTests(ApiFixture fixture)
{
    private const string TestAddressHeader = "X-Test-Address";

    [Fact]
    public async Task Unexpected_error_does_not_reveal_internals()
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        await using var factory = new DtpWebApplicationFactory(fixture.Settings, services => services
            .AddTransient<IRequestHandler<UpdateTourInforCommand, ApiResponse<TourResponse>>, FailingHandler>());
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;

        using var response = await client.SendJsonAsync("PUT", $"/api/tour/tourinfor/{Guid.NewGuid()}", new { title = "Tour" });

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var problem = await response.ReadJsonAsync();
        Assert.Equal(ExceptionExtensions.GenericMessage, problem.GetProperty("title").GetString());
        Assert.Equal(500, problem.GetProperty("status").GetInt32());
        Assert.NotEmpty(problem.GetProperty("traceId").GetString()!);
        Assert.DoesNotContain("   at ", body);
        Assert.DoesNotContain("Application.", body);
        Assert.DoesNotContain("Object reference", body);
    }

    private class FailingHandler : IRequestHandler<UpdateTourInforCommand, ApiResponse<TourResponse>>
    {
        public Task<ApiResponse<TourResponse>> Handle(UpdateTourInforCommand request, CancellationToken cancellationToken) =>
            throw new NullReferenceException();
    }

    [Fact]
    public async Task Business_error_keeps_its_message_and_status()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());

        using var response = await client.SendJsonAsync("POST", "/api/order", new
        {
            tourScheduleId = tour.ScheduleId, name = "Guest", phoneNumber = "0912345678", email = "guest@example.test",
            tickets = new[] { new { ticketTypeId = tour.TicketTypeId, quantity = 100_000 } }
        });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Ticket quantity is out of range", (await response.ReadJsonAsync()).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Unknown_id_that_only_the_database_notices_gives_400()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;

        using var response = await client.SendJsonAsync("POST", "/api/basket", new
        {
            items = new[] { new { tourScheduleId = Guid.NewGuid(), ticketTypeId = Guid.NewGuid(), quantity = 1 } }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("foreign key", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>For an id that was deleted after a handler had checked it.</summary>
    [Fact]
    public async Task Missing_row_that_the_database_notices_is_a_business_error()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => fixture.ExecuteDbAsync(async db =>
        {
            var basket = await db.Baskets.SingleAsync(x => x.UserId == user.Id);
            basket.AddItem(Guid.NewGuid(), Guid.NewGuid(), 1, 1);
            await db.SaveChangesAsync();
        }));

        var business = error.AsBusinessError();
        Assert.Equal(400, business.GetStatusCode());
        Assert.DoesNotContain("foreign key", business!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Only_business_errors_reach_an_api_response()
    {
        var log = new RecordingLoggerProvider();

        var unexpected = ApiResponse<string>.FromException(new InvalidOperationException("internal detail"), log);
        var business = ApiResponse<string>.FromException(new BusinessException("Known problem"), log);

        Assert.Equal([ExceptionExtensions.GenericMessage], unexpected.Errors);
        Assert.Equal(["Known problem"], business.Errors);
        Assert.Equal((500, 400), (unexpected.StatusCode, business.StatusCode));
        Assert.Equal(404, ApiResponse<string>.FromException(new NotFoundException("x"), log).StatusCode);
        Assert.Equal(403, ApiResponse<string>.FromException(new ForbiddenException("x"), log).StatusCode);
        Assert.Equal(409, ApiResponse<string>.FromException(new ConflictException("x"), log).StatusCode);
        // This one is made by the runtime, not by a business rule
        Assert.Equal(500, ApiResponse<string>.FromException(new AggregateException("x"), log).StatusCode);
        Assert.Contains("internal detail", string.Join('\n', log.Messages));
    }

    [Fact]
    public async Task Rate_limits_cors_and_trusted_proxies()
    {
        var settings = new Dictionary<string, string>(fixture.Settings)
        {
            ["Environment:RateLimiting:Login:PermitLimit"] = "3",
            ["Environment:RateLimiting:Register:PermitLimit"] = "1",
            ["Environment:RateLimiting:Password:PermitLimit"] = "1",
            ["Environment:RateLimiting:Refresh:PermitLimit"] = "1",
            ["Environment:RateLimiting:CompanyRegistration:PermitLimit"] = "1",
            ["Environment:RateLimiting:CompanyResubmission:PermitLimit"] = "1",
            ["Environment:RateLimiting:TourSearch:PermitLimit"] = "1",
            ["Environment:Cors:AllowedOrigins"] = "https://app.test/, https://admin.test",
            ["Environment:TrustedProxies"] = "10.0.0.1,10.1.0.0/16"
        };
        await using var factory = new DtpWebApplicationFactory(settings,
            services => services.AddSingleton<IStartupFilter, TestAddressFilter>());
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false
        });

        // Login: 3 requests per client, whatever a caller that is not a trusted proxy claims in the header
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.BadRequest, await LoginStatusAsync("192.0.2.1", $"198.51.100.{i}"));
        using (var limited = await LoginAsync("192.0.2.1", "198.51.100.9"))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            Assert.NotNull(limited.Headers.RetryAfter);
            var body = await limited.ReadJsonAsync();
            Assert.Equal(["success", "message", "data", "statusCode", "errors"], body.EnumerateObject().Select(x => x.Name));
            Assert.Equal(429, body.GetProperty("statusCode").GetInt32());
        }

        Assert.Equal(HttpStatusCode.BadRequest, await LoginStatusAsync("192.0.2.2"));

        // Behind trusted proxies the forwarded client counts, not the proxy
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.BadRequest, await LoginStatusAsync("10.0.0.1", "203.0.113.1, 10.1.2.3"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginStatusAsync("10.0.0.1", "203.0.113.1"));
        Assert.Equal(HttpStatusCode.BadRequest, await LoginStatusAsync("10.0.0.1", "203.0.113.2"));

        // One IPv6 network is one client
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.BadRequest, await LoginStatusAsync($"2001:db8::{i + 1}"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginStatusAsync("2001:db8::9"));

        foreach (var url in new[]
                 {
                     "/api/authentication/register", "/api/authentication/refresh", "/api/company", "/api/company/resubmit",
                     "/api/authentication/forget-password"
                 })
        {
            using var first = await client.SendJsonAsync("POST", url, new { });
            using var second = await client.SendJsonAsync("POST", url, new { });
            Assert.NotEqual(HttpStatusCode.TooManyRequests, first.StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        }

        // Shares its limit with forget-password
        using var reset = await client.SendJsonAsync("POST", "/api/authentication/reset-password", new { });
        Assert.Equal(HttpStatusCode.TooManyRequests, reset.StatusCode);

        foreach (var expected in new[] { HttpStatusCode.OK, HttpStatusCode.TooManyRequests })
        {
            using var search = await client.GetAsync("/api/tour/search");
            Assert.Equal(expected, search.StatusCode);
        }

        // Shares its limit with the search
        using var filters = await client.GetAsync("/api/tour/filters");
        Assert.Equal(HttpStatusCode.TooManyRequests, filters.StatusCode);

        Assert.Equal("https://app.test", await GetAllowedOriginAsync(client, "https://app.test"));
        Assert.Equal("https://admin.test", await GetAllowedOriginAsync(client, "https://admin.test"));
        Assert.Null(await GetAllowedOriginAsync(client, "https://evil.test"));

        Task<HttpResponseMessage> LoginAsync(string address, string? forwardedFor = null) => client.SendJsonAsync("POST",
            "/api/authentication/login", new { userName = "nobody", password = "Wrong-password-1" },
            forwardedFor is null
                ? [(TestAddressHeader, address)]
                : [(TestAddressHeader, address), ("X-Forwarded-For", forwardedFor)]);

        async Task<HttpStatusCode> LoginStatusAsync(string address, string? forwardedFor = null)
        {
            using var response = await LoginAsync(address, forwardedFor);
            return response.StatusCode;
        }
    }

    [Fact]
    public async Task Cors_is_closed_when_nothing_is_configured()
    {
        using var client = fixture.CreateClient();

        Assert.Null(await GetAllowedOriginAsync(client, "https://app.test"));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, "custom-firebase.json")]
    public async Task Missing_or_invalid_firebase_file_does_not_fail_the_operation(bool invalidFile, string? configuredFile)
    {
        var path = Path.Combine(AppContext.BaseDirectory, configuredFile ?? "firebase-adminsdk.json");
        Assert.False(File.Exists(path));
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        await fixture.UpdateUserAsync(user.Id, x => x.FcmToken = "secret-device-token");
        var log = new RecordingLoggerProvider();
        using var loggerFactory = new LoggerFactory([log]);

        if (invalidFile) await File.WriteAllTextAsync(path, "{ not json");
        try
        {
            await fixture.ExecuteDbAsync(async db =>
            {
                var service = new FcmService(db, Options.Create(new FirebaseSettings { CredentialFile = configuredFile }),
                    loggerFactory.CreateLogger<FcmService>());
                await service.SendToUserAsync(user.Id, "Title", "Body");
                await service.SendToRoleAsync(ApplicationRole.TOURIST, "Title", "Body");
            });
        }
        finally
        {
            if (invalidFile) File.Delete(path);
        }

        Assert.Contains(invalidFile ? "Notification failed" : "was not found", string.Join('\n', log.Messages));
        Assert.DoesNotContain("secret-device-token", string.Join('\n', log.Messages));
    }

    private static async Task<string?> GetAllowedOriginAsync(HttpClient client, string origin)
    {
        using var response = await client.SendJsonAsync("GET", "/api/tour", null, ("Origin", origin));
        return response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values) ? values.Single() : null;
    }

    /// <summary>The test server has no network connection, so the address comes from a header.</summary>
    private class TestAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[TestAddressHeader], out var address))
                    context.Connection.RemoteIpAddress = address;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}
