using System.Net;
using Api.IntegrationTests.Infrastructure;
using Application.Common;
using Domain.Constants;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class ValidationTests(ApiFixture fixture)
{
    private const string ConfirmUrl = "https://client.test/confirm";

    /// <summary>The behavior is skipped for other answers, so such a validator would silently do nothing.</summary>
    [Fact]
    public void Every_validator_is_registered_and_its_command_answers_with_an_api_response()
    {
        var validators = typeof(ApiResponse<>).Assembly.GetTypes()
            .Where(x => !x.IsAbstract && x.IsAssignableTo(typeof(IValidator))).ToList();
        using var scope = fixture.CreateScope();

        Assert.Equal(15, validators.Count);
        foreach (var validator in validators)
        {
            var command = validator.BaseType!.GetGenericArguments().Single();
            Assert.IsType(validator, scope.ServiceProvider.GetRequiredService(typeof(IValidator<>).MakeGenericType(command)));
            var response = command.GetInterfaces()
                .Single(x => x.IsGenericType && x.GetGenericTypeDefinition() == typeof(IRequest<>)).GetGenericArguments().Single();
            Assert.Equal(typeof(ApiResponse<>), response.GetGenericTypeDefinition());
        }
    }

    [Fact]
    public async Task Every_command_reports_all_errors_in_the_same_format()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN);
        using var admin = client;
        var companyId = await fixture.CreateCompanyAsync();

        await AssertInvalidAsync(admin, "POST", "/api/authentication/login", new { userName = "", password = "" },
            "UserName is required", "Password is required");
        await AssertInvalidAsync(admin, "POST", "/api/authentication/forget-password", new { email = "", confirmUrl = ConfirmUrl },
            "'Email' is not a valid email address.", "Email is required and must be a valid email address");
        await AssertInvalidAsync(admin, "POST", "/api/authentication/register",
            new { name = "", address = "a", email = "a@example.test", userName = "", phoneNumber = "0912345678", password = "x", confirmUrl = ConfirmUrl },
            "UserName is required", "Name is required");
        // These depend on the role of the caller
        await AssertInvalidAsync(admin, "POST", "/api/company", Company(null, ""), "Commission Rate is required.", "Address is required.");
        await AssertInvalidAsync(admin, "PUT", "/api/company", Company(companyId, ""), "Commission Rate is required.", "Address is required.");
        await AssertInvalidAsync(admin, "POST", "/api/user", new
        {
            name = "Name", userName = "name", email = "a@example.test", address = "a", phoneNumber = "0912345678",
            companyId = Guid.Empty, confirmUrl = ConfirmUrl
        }, "Company Name is required", "A valid role is required");
        await AssertInvalidAsync(admin, "PUT", "/api/user",
            new { id = user.Id, userName = user.UserName, name = "", email = user.Email, phoneNumber = "1", address = "a" },
            "Name is required", "A valid Vietnamese phone number is required.");
    }

    [Fact]
    public async Task Permission_comes_before_validation_and_the_link_before_both()
    {
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, await fixture.CreateCompanyAsync())).Client;
        var stranger = await fixture.CreateUserAsync(ApplicationRole.TOURIST);

        using var company = await client.SendJsonAsync("PUT", "/api/company", Company(await fixture.CreateCompanyAsync(), ""));
        Assert.Equal(HttpStatusCode.Forbidden, company.StatusCode);
        using var profile = await SendProfileAsync(null);
        Assert.Equal(HttpStatusCode.Forbidden, profile.StatusCode);
        using var link = await SendProfileAsync("https://evil.test");
        Assert.Equal(HttpStatusCode.BadRequest, link.StatusCode);
        Assert.Equal(ConfirmUrlPolicy.RejectedMessage, (await link.ReadJsonAsync()).GetProperty("message").GetString());

        Task<HttpResponseMessage> SendProfileAsync(string? confirmUrl) => client.SendJsonAsync("PUT", "/api/user",
            new { id = stranger.Id, userName = "", name = "", email = "", phoneNumber = "", address = "", confirmUrl });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task New_basket_item_needs_a_quantity(int quantity)
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var tour = await fixture.CreateTourAsync(await fixture.CreateCompanyAsync());

        using var response = await client.SendJsonAsync("POST", "/api/basket", new
        {
            items = new[] { new { tourScheduleId = tour.ScheduleId, ticketTypeId = tour.TicketTypeId, quantity } }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(await fixture.ExecuteDbAsync(db => db.TourBasketItems.AnyAsync(x => x.Basket.UserId == user.Id)));
    }

    private static object Company(Guid? id, string address) => new
    {
        id, name = $"company{Guid.NewGuid():N}", email = $"{Guid.NewGuid():N}@example.test", phone = "0912345678", address, taxCode = "123"
    };

    private static async Task AssertInvalidAsync(HttpClient client, string method, string url, object body, params string[] errors)
    {
        using var response = await client.SendJsonAsync(method, url, body);
        var json = await response.ReadJsonAsync();

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{url}: {json}");
        Assert.Equal("Validation failed", json.GetProperty("message").GetString());
        Assert.Equal(errors, json.GetProperty("error").EnumerateArray().Select(x => x.GetString()));
    }
}
