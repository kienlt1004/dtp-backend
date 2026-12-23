using System.Net;
using Api.IntegrationTests.Infrastructure;
using Application.Messaging;
using Domain.Constants;
using Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class UserTests(ApiFixture fixture)
{
    private const string ConfirmUrl = "https://client.test/confirm";

    [Fact]
    public async Task Profile_can_be_changed_by_its_owner_and_admins_only()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var (user, self) = await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId);
        using var _ = self;
        using var colleague = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        using var tourist = (await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.Forbidden, await PutAsync(colleague, user, name: "Hacked"));
        Assert.Equal(HttpStatusCode.Forbidden, await PutAsync(tourist, user, name: "Hacked"));
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        Assert.Equal(HttpStatusCode.OK, await PutAsync(self, user, name: "By owner", role: user.Role));
        Assert.Equal("By owner", (await fixture.GetUserAsync(user.Id)).Name);
        Assert.Equal(HttpStatusCode.OK, await PutAsync(admin, user, name: "By admin"));
        Assert.Equal("By admin", (await fixture.GetUserAsync(user.Id)).Name);
        Assert.Equal([ApplicationRole.MANAGER], await GetRolesAsync(user.Id));
    }

    [Fact]
    public async Task Only_admins_change_roles_and_the_user_has_to_log_in_again()
    {
        var (user, self) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = self;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.Forbidden, await PutAsync(self, user, name: "New", role: ApplicationRole.ADMIN));
        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(admin, user, name: "New", role: "Root"));
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        Assert.Equal(HttpStatusCode.OK, await PutAsync(admin, user, role: ApplicationRole.MANAGER));

        Assert.Equal([ApplicationRole.MANAGER], await GetRolesAsync(user.Id));
        using var oldToken = await self.GetAsync("/api/user/me");
        Assert.Equal(HttpStatusCode.Unauthorized, oldToken.StatusCode);
    }

    [Fact]
    public async Task Rejected_profile_is_not_saved()
    {
        var other = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (user, self) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = self;
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(self, user with { UserName = other.UserName }, name: "New"));

        Assert.Equal(before, await fixture.GetDatabaseStateAsync());
    }

    [Fact]
    public async Task User_details_are_visible_within_scope()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var (user, self) = await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId);
        var callers = new (HttpClient Client, HttpStatusCode Expected)[]
        {
            (self, HttpStatusCode.OK),
            ((await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client, HttpStatusCode.OK),
            ((await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client, HttpStatusCode.OK),
            ((await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId)).Client, HttpStatusCode.OK),
            ((await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, await fixture.CreateCompanyAsync())).Client,
                HttpStatusCode.Forbidden),
            ((await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR)).Client, HttpStatusCode.Forbidden),
            ((await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST)).Client, HttpStatusCode.Forbidden),
            (fixture.CreateClient(), HttpStatusCode.Unauthorized)
        };

        foreach (var (client, expected) in callers)
        {
            using var response = await client.GetAsync($"/api/user/{user.Id}");
            Assert.Equal(expected, response.StatusCode);
            client.Dispose();
        }
    }

    [Fact]
    public async Task User_can_be_deactivated_by_itself_an_admin_or_its_operator()
    {
        var companyId = await fixture.CreateCompanyAsync();
        var manager = await fixture.CreateUserAsync(ApplicationRole.MANAGER, companyId);
        var otherOperator = await fixture.CreateUserAsync(ApplicationRole.OPERATOR, companyId);
        var tourist = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        using var ownOperator = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        using var colleague = (await fixture.CreateLoggedInUserAsync(ApplicationRole.MANAGER, companyId)).Client;
        using var foreignOperator = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR,
            await fixture.CreateCompanyAsync())).Client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        using var self = await fixture.CreateAuthenticatedClientAsync(tourist);
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.Forbidden, await DeleteAsync(foreignOperator, manager.Id));
        Assert.Equal(HttpStatusCode.Forbidden, await DeleteAsync(colleague, manager.Id));
        Assert.Equal(HttpStatusCode.Forbidden, await DeleteAsync(self, manager.Id));
        Assert.Equal(HttpStatusCode.Forbidden, await DeleteAsync(ownOperator, otherOperator.Id));
        Assert.Equal(HttpStatusCode.Forbidden, await DeleteAsync(ownOperator, tourist.Id));
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        Assert.Equal(HttpStatusCode.OK, await DeleteAsync(ownOperator, manager.Id));
        Assert.Equal(HttpStatusCode.OK, await DeleteAsync(self, tourist.Id));
        Assert.Equal(HttpStatusCode.OK, await DeleteAsync(admin, otherOperator.Id));
        foreach (var id in new[] { manager.Id, tourist.Id, otherOperator.Id })
        {
            Assert.False((await fixture.GetUserAsync(id)).IsActive);
        }
    }

    [Fact]
    public async Task Last_active_admin_cannot_be_deactivated_or_demoted()
    {
        var (admin, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN);
        using var _ = client;
        var otherAdmins = await fixture.ExecuteDbAsync(db => db.Users
            .Where(x => x.IsActive && x.Id != admin.Id && db.UserRoles.Any(r => r.UserId == x.Id
                && db.Roles.Any(role => role.Id == r.RoleId && role.Name == ApplicationRole.ADMIN)))
            .Select(x => x.Id).ToListAsync());
        await SetActiveAsync(false);
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, await DeleteAsync(client, admin.Id));
            Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(client, admin, role: ApplicationRole.TOURIST));
            Assert.True((await fixture.GetUserAsync(admin.Id)).IsActive);
            Assert.Equal([ApplicationRole.ADMIN], await GetRolesAsync(admin.Id));
        }
        finally
        {
            await SetActiveAsync(true);
        }

        Assert.Equal(HttpStatusCode.OK, await DeleteAsync(client, admin.Id));

        Task SetActiveAsync(bool active) => fixture.ExecuteDbAsync(db => db.Users
            .Where(x => otherAdmins.Contains(x.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, active)));
    }

    [Fact]
    public async Task Operator_only_creates_managers_of_its_own_company()
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var client = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR, companyId)).Client;
        using var withoutCompany = (await fixture.CreateLoggedInUserAsync(ApplicationRole.OPERATOR)).Client;
        var userName = NewUserName();

        Assert.Equal(HttpStatusCode.OK,
            await CreateAsync(client, userName, ApplicationRole.ADMIN, await fixture.CreateCompanyAsync()));
        Assert.Equal(HttpStatusCode.Forbidden,
            await CreateAsync(withoutCompany, NewUserName(), ApplicationRole.MANAGER, companyId));

        var user = await fixture.ExecuteDbAsync(db => db.Users.SingleAsync(x => x.UserName == userName));
        Assert.Equal(companyId, user.CompanyId);
        Assert.Equal([ApplicationRole.MANAGER], await GetRolesAsync(user.Id));
    }

    [Fact]
    public async Task Admin_chooses_a_known_role_and_the_new_user_gets_a_random_password()
    {
        var companyId = await fixture.CreateCompanyAsync();
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var userName = NewUserName();
        var before = await fixture.GetDatabaseStateAsync();

        Assert.Equal(HttpStatusCode.BadRequest, await CreateAsync(admin, userName, "Root", companyId));
        Assert.Equal(HttpStatusCode.BadRequest, await CreateAsync(admin, userName, null, companyId));
        Assert.Equal(HttpStatusCode.BadRequest, await CreateAsync(admin, userName, ApplicationRole.OPERATOR, Guid.NewGuid()));
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        Assert.Equal(HttpStatusCode.OK, await CreateAsync(admin, userName, ApplicationRole.OPERATOR, companyId));

        var message = fixture.Factory.PublishedMessages.OfType<UserCreated>().Single(x => x.UserName == userName);
        Assert.Equal(16, message.DefaultPassword.Length);
        Assert.DoesNotContain(userName, message.DefaultPassword);
        await fixture.ConfirmAsync(message.ConfirmUrl);
        Assert.NotEmpty(await fixture.GetTokenAsync(userName, message.DefaultPassword));
    }

    [Fact]
    public async Task New_email_is_used_only_after_it_is_confirmed()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var newEmail = $"new{Guid.NewGuid():N}@example.test";
        var before = await fixture.GetDatabaseStateAsync();

        using var withoutUrl = await SendProfileAsync(client, user, name: "Changed", email: newEmail);
        Assert.Equal(HttpStatusCode.BadRequest, withoutUrl.StatusCode);
        Assert.Contains("ConfirmUrl", await withoutUrl.Content.ReadAsStringAsync());
        Assert.Equal(before, await fixture.GetDatabaseStateAsync());

        Assert.Equal(HttpStatusCode.OK, await PutAsync(client, user, email: newEmail, confirmUrl: ConfirmUrl));
        Assert.Equal(user.Email, (await fixture.GetUserAsync(user.Id)).Email);
        Assert.NotEmpty(await fixture.GetTokenAsync(user.Email, user.Password));

        var link = GetEmailChangeLink(newEmail);
        await fixture.ConfirmAsync(link);

        var changed = await fixture.GetUserAsync(user.Id);
        Assert.Equal(newEmail, changed.Email);
        Assert.True(changed.EmailConfirmed);
        Assert.NotEmpty(await fixture.GetTokenAsync(newEmail, user.Password));
        Assert.Equal(HttpStatusCode.NotFound, await ConfirmStatusAsync(link));
    }

    [Fact]
    public async Task Email_taken_by_someone_else_is_refused_when_requested_and_when_confirmed()
    {
        var other = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var newEmail = $"new{Guid.NewGuid():N}@example.test";

        Assert.Equal(HttpStatusCode.BadRequest, await PutAsync(client, user, email: other.Email, confirmUrl: ConfirmUrl));
        Assert.Equal(HttpStatusCode.OK, await PutAsync(client, user, email: newEmail, confirmUrl: ConfirmUrl));
        await fixture.UpdateUserAsync(other.Id, x =>
        {
            x.Email = newEmail;
            x.NormalizedEmail = newEmail.ToUpperInvariant();
        });

        Assert.Equal(HttpStatusCode.BadRequest, await ConfirmStatusAsync(GetEmailChangeLink(newEmail)));
        Assert.Equal(user.Email, (await fixture.GetUserAsync(user.Id)).Email);
    }

    [Fact]
    public async Task Older_email_links_stop_working_after_a_newer_change_or_a_password_change()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var first = $"first{Guid.NewGuid():N}@example.test";
        var second = $"second{Guid.NewGuid():N}@example.test";

        Assert.Equal(HttpStatusCode.OK, await PutAsync(client, user, email: first, confirmUrl: ConfirmUrl));
        Assert.Equal(HttpStatusCode.OK, await PutAsync(client, user, email: second, confirmUrl: ConfirmUrl));
        Assert.Equal(HttpStatusCode.NotFound, await ConfirmStatusAsync(GetEmailChangeLink(first)));

        using var changed = await client.SendJsonAsync("PUT", "/api/user/password",
            new { oldPassword = user.Password, newPassword = TestConfiguration.RandomPassword() });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await ConfirmStatusAsync(GetEmailChangeLink(second)));
        Assert.Equal(user.Email, (await fixture.GetUserAsync(user.Id)).Email);
    }

    [Fact]
    public async Task Forget_password_answers_the_same_for_unknown_emails()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        using var client = fixture.CreateClient();
        var unknown = $"unknown{Guid.NewGuid():N}@example.test";

        using var knownResponse = await ForgetPasswordAsync(client, user.Email);
        using var unknownResponse = await ForgetPasswordAsync(client, unknown);

        Assert.Equal(HttpStatusCode.OK, knownResponse.StatusCode);
        Assert.Equal(knownResponse.StatusCode, unknownResponse.StatusCode);
        Assert.Equal(await knownResponse.Content.ReadAsStringAsync(), await unknownResponse.Content.ReadAsStringAsync());
        var messages = fixture.Factory.PublishedMessages.OfType<PasswordForget>().ToList();
        Assert.Contains(messages, x => x.Email == user.Email);
        Assert.DoesNotContain(messages, x => x.Email == unknown);
    }

    [Theory]
    [InlineData("decoded")]
    [InlineData("spaces")]
    [InlineData("raw")]
    public async Task Reset_token_with_a_plus_sign_works(string variant)
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        using var client = fixture.CreateClient();
        string url, token;
        var attempts = 0;
        do
        {
            using var response = await ForgetPasswordAsync(client, user.Email);
            url = fixture.Factory.PublishedMessages.OfType<PasswordForget>().Last(x => x.Email == user.Email).ConfirmUrl;
            token = TestData.GetConfirmationToken(url);
        } while (!token.Contains('+') && ++attempts < 50);

        Assert.Contains('+', token);
        Assert.DoesNotContain('+', url);
        var newPassword = TestConfiguration.RandomPassword();

        using var reset = await client.SendJsonAsync("POST", "/api/authentication/reset-password", new
        {
            confirmationToken = variant switch
            {
                "spaces" => token.Replace('+', ' '),
                "raw" => url.Split("confirmationToken=")[1],
                _ => token
            },
            newPassword
        });

        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.NotEmpty(await fixture.GetTokenAsync(user.UserName, newPassword));
    }

    private static string NewUserName() => $"user{Guid.NewGuid():N}";

    private string GetEmailChangeLink(string newEmail) =>
        fixture.Factory.PublishedMessages.OfType<EmailConfirmed>().Single(x => x.Email == newEmail).ConfirmUrl;

    private async Task<HttpStatusCode> ConfirmStatusAsync(string link)
    {
        using var client = fixture.CreateClient();
        using var response = await client.SendJsonAsync("POST", "/api/authentication/confirmation",
            new { confirmationToken = TestData.GetConfirmationToken(link) });
        return response.StatusCode;
    }

    private static Task<HttpResponseMessage> ForgetPasswordAsync(HttpClient client, string email) =>
        client.SendJsonAsync("POST", "/api/authentication/forget-password", new { email, confirmUrl = ConfirmUrl });

    private static async Task<HttpStatusCode> CreateAsync(HttpClient client, string userName, string? roleName, Guid companyId)
    {
        using var response = await client.SendJsonAsync("POST", "/api/user", new
        {
            name = "New User",
            userName,
            email = $"{userName}@example.test",
            address = "1 Test Street",
            roleName,
            phoneNumber = "0912345678",
            companyId,
            confirmUrl = ConfirmUrl
        });
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> DeleteAsync(HttpClient client, string userId)
    {
        using var response = await client.DeleteAsync($"/api/user/{userId}");
        return response.StatusCode;
    }

    private static async Task<HttpStatusCode> PutAsync(HttpClient client, TestUser user, string name = "Test User",
        string? email = null, string? role = null, string? confirmUrl = null)
    {
        using var response = await SendProfileAsync(client, user, name, email, role, confirmUrl);
        return response.StatusCode;
    }

    private static Task<HttpResponseMessage> SendProfileAsync(HttpClient client, TestUser user, string name = "Test User",
        string? email = null, string? role = null, string? confirmUrl = null) =>
        client.SendJsonAsync("PUT", "/api/user", new
        {
            id = user.Id,
            userName = user.UserName,
            name,
            email = email ?? user.Email,
            phoneNumber = "0912345678",
            address = "1 Test Street",
            roleName = role ?? "",
            confirmUrl
        });

    private Task<List<string?>> GetRolesAsync(string userId) => fixture.ExecuteDbAsync(db =>
        db.UserRoles.Where(x => x.UserId == userId)
            .Join(db.Roles, x => x.RoleId, x => x.Id, (_, role) => role.Name)
            .ToListAsync());
}
