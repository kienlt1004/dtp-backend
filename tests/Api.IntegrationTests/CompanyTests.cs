using System.Net;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Application.Messaging;
using Domain.Constants;
using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class CompanyTests(ApiFixture fixture)
{
    [Fact]
    public async Task Registration_is_public_but_the_commission_is_not_chosen_by_the_applicant()
    {
        using var anonymous = fixture.CreateClient();
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var name = NewName();
        var withoutCommission = NewName();
        var byAdmin = NewName();

        Assert.Equal(HttpStatusCode.OK, await SendAsync(anonymous, "POST", Company(name, 77)));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(anonymous, "POST", Company(withoutCommission, 0)));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(admin, "POST", Company(byAdmin, 15)));

        Assert.Equal(Domain.Entities.Company.DefaultCommissionRate, (await GetAsync(name)).CommissionRate);
        Assert.Equal(Domain.Entities.Company.DefaultCommissionRate, (await GetAsync(withoutCommission)).CommissionRate);
        Assert.Equal(15, (await GetAsync(byAdmin)).CommissionRate);
        Assert.Contains(fixture.Fcm.RoleNotifications, x => x.Role == ApplicationRole.ADMIN && x.Body.Contains(name));
        Assert.DoesNotContain(fixture.Fcm.UserNotifications, x => x.Body.Contains(name));
    }

    [Fact]
    public async Task Operator_updates_only_its_own_company_and_never_the_commission()
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var owner = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        using var stranger = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR,
            await fixture.CreateCompanyAsync())).Client;
        using var withoutCompany = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(stranger, "PUT", Company(NewName(), 1, companyId)));
        Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(withoutCompany, "PUT", Company(NewName(), 1, companyId)));
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        var byOwner = NewName();
        Assert.Equal(HttpStatusCode.OK, await SendAsync(owner, "PUT", Company(byOwner, 1, companyId)));
        Assert.Equal(10, (await GetAsync(byOwner)).CommissionRate);

        var byAdmin = NewName();
        Assert.Equal(HttpStatusCode.OK, await SendAsync(admin, "PUT", Company(byAdmin, 25, companyId)));
        Assert.Equal(25, (await GetAsync(byAdmin)).CommissionRate);
    }

    [Fact]
    public async Task Update_keeps_the_own_name_saves_the_address_and_refuses_names_of_others()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var other = await fixture.ExecuteDbAsync(async db =>
        {
            var id = await fixture.CreateCompanyAsync();
            return await db.Companies.AsNoTracking().SingleAsync(x => x.Id == id);
        });
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var name = NewName();
        Assert.Equal(HttpStatusCode.OK, await SendAsync(admin, "PUT", Company(name, 15, companyId)));

        // The same name and email again, with another address and a commission of exactly 0
        Assert.Equal(HttpStatusCode.OK, await SendAsync(admin, "PUT", Company(name, 0, companyId, address: "2 New Street")));
        var company = await GetAsync(name);
        Assert.Equal((0, "2 New Street"), (company.CommissionRate, company.Address));

        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(admin, "PUT", Company(other.Name, 0, companyId, email: "x@example.test")));
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(admin, "PUT", Company(name, 0, companyId, email: other.Email)));
        // Left out, it must not silently become 0
        Assert.Equal(HttpStatusCode.BadRequest, await SendAsync(admin, "PUT", Company(name, null, companyId)));
        Assert.Equal(HttpStatusCode.NotFound, await SendAsync(admin, "PUT", Company(NewName(), 1, Guid.NewGuid())));

        var free = NewName();
        Assert.Equal(HttpStatusCode.OK, await SendAsync(admin, "POST", Company(free, 0)));
        Assert.Equal(0, (await GetAsync(free)).CommissionRate);
    }

    [Fact]
    public async Task Unknown_company_gives_404()
    {
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;

        using var read = await admin.GetAsync($"/api/company/{Guid.NewGuid()}");
        using var deleted = await admin.DeleteAsync($"/api/company/{Guid.NewGuid()}");
        using var granted = await admin.SendJsonAsync("PUT", "/api/company/grant",
            new { companyId = Guid.NewGuid(), confirmUrl = "https://client.test/confirm" });

        Assert.All(new[] { read, deleted, granted }, x => Assert.Equal(HttpStatusCode.NotFound, x.StatusCode));
    }

    [Fact]
    public async Task Admin_can_delete_a_company()
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;

        using var response = await admin.DeleteAsync($"/api/company/{companyId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(await fixture.ExecuteDbAsync(db => db.Companies.AnyAsync(x => x.Id == companyId)));
    }

    [Fact]
    public async Task Staff_details_are_hidden_from_outsiders()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var (staff, member) = await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId);
        using var _ = member;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        using var tourist = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var anonymous = fixture.CreateClient();

        foreach (var (client, visible) in new[] { (member, true), (admin, true), (tourist, false), (anonymous, false) })
        {
            using var response = await client.GetAsync($"/api/company/{companyId}");
            var data = (await response.ReadJsonAsync()).GetProperty("data");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(visible ? 1 : 0, data.GetProperty("staffs").GetArrayLength());
            Assert.Equal(visible, data.ToString().Contains(staff.Email));
        }
    }

    [Fact]
    public async Task Contact_data_and_commission_are_hidden_from_outsiders()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var tour = await fixture.CreateTourAsync(companyId);
        var company = await fixture.ExecuteDbAsync(db => db.Companies.AsNoTracking().SingleAsync(x => x.Id == companyId));
        using var member = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        using var stranger = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR,
            await fixture.CreateCompanyAsync())).Client;
        using var tourist = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var anonymous = fixture.CreateClient();
        string[] hidden = ["email", "phone", "taxCode", "commissionRate"];

        foreach (var client in new[] { member, admin })
        {
            var data = await GetDetailsAsync(client);
            Assert.Equal((company.Email, company.Phone, company.TaxCode, company.CommissionRate),
                (data.GetProperty("email").GetString(), data.GetProperty("phone").GetString(),
                    data.GetProperty("taxCode").GetString(), data.GetProperty("commissionRate").GetDouble()));
        }

        foreach (var client in new[] { stranger, tourist, anonymous })
        {
            var data = await GetDetailsAsync(client);
            Assert.All(hidden, x => Assert.Equal(JsonValueKind.Null, data.GetProperty(x).ValueKind));
            Assert.Equal((company.Name, company.Address, true), (data.GetProperty("name").GetString(),
                data.GetProperty("address").GetString(), data.GetProperty("licensed").GetBoolean()));
            Assert.Equal(tour.TourId, Assert.Single(data.GetProperty("tours").EnumerateArray()).GetProperty("id").GetGuid());
        }

        async Task<JsonElement> GetDetailsAsync(HttpClient client)
        {
            using var response = await client.GetAsync($"/api/company/{companyId}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.ReadJsonAsync()).GetProperty("data");
        }
    }

    [Theory]
    [InlineData(CompanyStatus.Pending)]
    [InlineData(CompanyStatus.Rejected)]
    public async Task Company_that_is_not_approved_looks_unknown_to_outsiders(CompanyStatus status)
    {
        var companyId = await fixture.CreateCompanyAsync();
        await fixture.ExecuteDbAsync(db => db.Companies.Where(x => x.Id == companyId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, status)));
        using var member = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        using var stranger = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR,
            await fixture.CreateCompanyAsync())).Client;
        using var tourist = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var anonymous = fixture.CreateClient();

        foreach (var client in new[] { stranger, tourist, anonymous })
        {
            var hidden = await GetAsync(client, companyId);
            Assert.Equal(HttpStatusCode.NotFound, hidden.Status);
            Assert.Equal(await GetAsync(client, Guid.NewGuid()), hidden);
        }

        foreach (var client in new[] { member, admin })
        {
            var visible = await GetAsync(client, companyId);
            Assert.Equal(HttpStatusCode.OK, visible.Status);
            Assert.Contains("0912345678", visible.Body);
        }

        static async Task<(HttpStatusCode Status, string Body)> GetAsync(HttpClient client, Guid id)
        {
            using var response = await client.GetAsync($"/api/company/{id}");
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Tour_list_shows_the_commission_only_to_the_company_and_admins()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var tour = await fixture.CreateTourAsync(companyId);
        using var member = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        using var stranger = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR,
            await fixture.CreateCompanyAsync())).Client;
        using var tourist = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var anonymous = fixture.CreateClient();
        var url = $"/api/tour?$filter=id eq {tour.TourId}";

        // The anonymous client comes last and twice, so that an answer for insiders in the cache would show
        foreach (var (client, visible) in new[]
                 {
                     (member, true), (admin, true), (stranger, false), (tourist, false), (anonymous, false), (anonymous, false)
                 })
        {
            var rate = Assert.Single(await GetToursAsync(client, url)).GetProperty("commissionRate");
            Assert.Equal(visible ? JsonValueKind.Number : JsonValueKind.Null, rate.ValueKind);
            if (visible) Assert.Equal(10, rate.GetDouble());

            // Nor can it be guessed with a filter
            Assert.Equal(visible ? 1 : 0, (await GetToursAsync(client, url + " and commissionRate gt 1")).Count);
        }

        static async Task<List<JsonElement>> GetToursAsync(HttpClient client, string url)
        {
            using var response = await client.GetAsync(url);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return (await response.ReadJsonAsync()).EnumerateArray().ToList();
        }
    }

    [Fact]
    public async Task Granted_company_gets_an_operator_with_a_random_password_that_works()
    {
        using var anonymous = fixture.CreateClient();
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var name = NewName();
        Assert.Equal(HttpStatusCode.OK, await SendAsync(anonymous, "POST", Company(name, 0)));
        var company = await GetAsync(name);

        using var response = await admin.SendJsonAsync("PUT", "/api/company/grant",
            new { companyId = company.Id, confirmUrl = "https://client.test/confirm" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var message = fixture.Factory.PublishedMessages.OfType<UserCreated>().Single(x => x.Email == company.Email);
        Assert.DoesNotContain(message.UserName, message.DefaultPassword);
        Assert.Equal(name, message.CompanyName);

        await fixture.ConfirmAsync(message.ConfirmUrl);
        Assert.NotEmpty(await fixture.GetTokenAsync(message.UserName, message.DefaultPassword));
        var user = await fixture.ExecuteDbAsync(db => db.Users.SingleAsync(x => x.Email == company.Email));
        Assert.Equal(company.Id, user.CompanyId);
    }

    private static string NewName() => $"company{Guid.NewGuid():N}";

    private static object Company(string name, double? commissionRate, Guid? id = null, string? email = null,
        string address = "1 Test Street") => new
    {
        id = id ?? Guid.Empty,
        name,
        email = email ?? $"{name}@example.test",
        phone = "0912345678",
        address,
        taxCode = name[^20..],
        commissionRate
    };

    private static async Task<HttpStatusCode> SendAsync(HttpClient client, string method, object body)
    {
        using var response = await client.SendJsonAsync(method, "/api/company", body);
        return response.StatusCode;
    }

    private Task<Company> GetAsync(string name) =>
        fixture.ExecuteDbAsync(db => db.Companies.AsNoTracking().SingleAsync(x => x.Name == name));
}
