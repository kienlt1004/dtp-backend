using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;
using Application.Messaging;
using Domain.Constants;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class SessionTests(ApiFixture fixture)
{
    [Fact]
    public async Task Refresh_rotates_the_token_and_does_not_need_an_access_token()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (_, refreshToken) = await LoginAsync(user);

        var second = await RefreshAsync(refreshToken);
        var reused = await RefreshAsync(refreshToken);

        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.Equal(HttpStatusCode.OK, await GetMeAsync(second.AccessToken));
        Assert.Equal(HttpStatusCode.BadRequest, reused.Status);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(second.RefreshToken)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await RefreshAsync("nonsense")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await RefreshAsync($"{user.Id}.nonsense")).Status);
    }

    [Fact]
    public async Task Refresh_accepts_an_expired_access_token_and_revokes_a_valid_one()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (accessToken, refreshToken) = await LoginAsync(user);
        var expired = CreateToken(user.Id, DateTime.UtcNow.AddHours(-1));
        Assert.Equal(HttpStatusCode.Unauthorized, await GetMeAsync(expired));

        var first = await RefreshAsync(refreshToken, expired);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(HttpStatusCode.OK, await GetMeAsync(accessToken));

        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(first.RefreshToken, accessToken)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, await GetMeAsync(accessToken));
    }

    [Fact]
    public async Task Concurrent_uses_of_one_refresh_token_succeed_once()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (_, refreshToken) = await LoginAsync(user);

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => RefreshAsync(refreshToken)));

        Assert.Single(results, x => x.Status == HttpStatusCode.OK);
    }

    [Fact]
    public async Task Redis_never_holds_the_refresh_token_itself()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (_, refreshToken) = await LoginAsync(user);
        var redis = fixture.Factory.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var key = $"{ApplicationConst.RefreshTokenPrefix}:{user.Id}";

        var stored = (string?)await redis.StringGetAsync(key);
        var expiry = await redis.KeyTimeToLiveAsync(key);

        Assert.NotNull(stored);
        Assert.DoesNotContain(refreshToken.Split('.')[1], stored);
        Assert.InRange(expiry!.Value, TimeSpan.FromDays(6.9), TimeSpan.FromDays(7));
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (accessToken, refreshToken) = await LoginAsync(user);
        using var client = CreateClient(accessToken);

        using var response = await client.PostAsync("/api/authentication/logout", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await GetMeAsync(accessToken));
        Assert.Equal(HttpStatusCode.BadRequest, (await RefreshAsync(refreshToken)).Status);
    }

    [Fact]
    public async Task Password_change_revokes_old_tokens_and_an_immediate_login_works()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (oldToken, oldRefreshToken) = await LoginAsync(user);
        var withoutIssueTime = CreateToken(user.Id, DateTime.UtcNow.AddHours(1));
        Assert.Equal(HttpStatusCode.OK, await GetMeAsync(withoutIssueTime));
        var newPassword = TestConfiguration.RandomPassword();
        using var client = CreateClient(oldToken);

        using var response = await client.SendJsonAsync("PUT", "/api/user/password",
            new { oldPassword = user.Password, newPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // The old token is still sent, as clients with a global header do
        using var login = await ApiFixture.LoginAsync(client, user.UserName, newPassword);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var newToken = (await login.ReadJsonAsync()).GetProperty("data").GetProperty("accessToken").GetString()!;

        Assert.Equal(HttpStatusCode.OK, await GetMeAsync(newToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await GetMeAsync(oldToken));
        Assert.Equal(HttpStatusCode.Unauthorized, await GetMeAsync(withoutIssueTime));
        Assert.Equal(HttpStatusCode.BadRequest, (await RefreshAsync(oldRefreshToken)).Status);
    }

    [Fact]
    public async Task Deactivated_user_loses_the_session_and_cannot_log_in()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (accessToken, refreshToken) = await LoginAsync(user);
        using var client = CreateClient(accessToken);

        using var response = await client.DeleteAsync($"/api/user/{user.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await GetMeAsync(accessToken));
        Assert.Equal(HttpStatusCode.BadRequest, (await RefreshAsync(refreshToken)).Status);
        Assert.Equal(await GetLoginErrorAsync(user.UserName, "Wrong-password-1"),
            await GetLoginErrorAsync(user.UserName, user.Password));
    }

    [Fact]
    public async Task Password_reset_ends_the_session()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (accessToken, refreshToken) = await LoginAsync(user);
        using var client = fixture.CreateClient();
        using var forget = await client.SendJsonAsync("POST", "/api/authentication/forget-password",
            new { email = user.Email, confirmUrl = "https://client.test/confirm" });
        var message = fixture.Factory.PublishedMessages.OfType<PasswordForget>().Single(x => x.Email == user.Email);
        var reset = new
        {
            confirmationToken = TestData.GetConfirmationToken(message.ConfirmUrl),
            newPassword = TestConfiguration.RandomPassword()
        };

        using var response = await client.SendJsonAsync("POST", "/api/authentication/reset-password", reset);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await GetMeAsync(accessToken));
        Assert.Equal(HttpStatusCode.BadRequest, (await RefreshAsync(refreshToken)).Status);
        Assert.NotEmpty(await fixture.GetTokenAsync(user.UserName, reset.newPassword));
        using var reused = await client.SendJsonAsync("POST", "/api/authentication/reset-password", reset);
        Assert.False(reused.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Refresh_is_refused_for_an_inactive_user()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (_, refreshToken) = await LoginAsync(user);
        await fixture.UpdateUserAsync(user.Id, x => x.Deactivate());

        Assert.Equal(HttpStatusCode.BadRequest, (await RefreshAsync(refreshToken)).Status);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)] // seeded accounts
    [InlineData(true, true)]
    public async Task Five_wrong_passwords_lock_the_account_for_a_while(bool lockoutEnabled, bool parallel)
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        await fixture.UpdateUserAsync(user.Id, x => x.LockoutEnabled = lockoutEnabled);
        string? wrongPasswordError = null;

        if (parallel)
        {
            await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => GetLoginErrorAsync(user.UserName, "Wrong-password-1")));
        }
        else
        {
            for (var i = 0; i < 5; i++) wrongPasswordError = await GetLoginErrorAsync(user.UserName, "Wrong-password-1");
        }

        var lockedError = await GetLoginErrorAsync(user.UserName, user.Password);
        if (wrongPasswordError is not null) Assert.Equal(wrongPasswordError, lockedError);
        var lockoutEnd = (await fixture.GetUserAsync(user.Id)).LockoutEnd;
        Assert.NotNull(lockoutEnd);
        Assert.InRange(lockoutEnd.Value - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5.1));

        await fixture.UpdateUserAsync(user.Id, x => x.LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.NotEmpty(await fixture.GetTokenAsync(user.UserName, user.Password));
    }

    [Fact]
    public async Task Successful_login_resets_the_failure_count()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);

        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 4; i++) await GetLoginErrorAsync(user.UserName, "Wrong-password-1");
            Assert.NotEmpty(await fixture.GetTokenAsync(user.UserName, user.Password));
        }

        Assert.Equal(0, (await fixture.GetUserAsync(user.Id)).AccessFailedCount);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("null")]
    [InlineData("a.b.c")]
    public async Task Unreadable_token_gets_401(string token)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await GetMeAsync(token));

        using var client = CreateClient(token);
        using var publicEndpoint = await client.GetAsync("/api/tour");
        Assert.Equal(HttpStatusCode.Unauthorized, publicEndpoint.StatusCode);
    }

    [Fact]
    public async Task Forged_token_is_not_trusted()
    {
        var user = await fixture.CreateUserAsync(ApplicationRole.TOURIST);
        var (accessToken, refreshToken) = await LoginAsync(user);
        var tokenId = new JwtSecurityTokenHandler().ReadJwtToken(accessToken).Id;
        var forged = CreateToken(user.Id, DateTime.UtcNow.AddHours(1), new string('x', 64), tokenId);

        Assert.Equal(HttpStatusCode.Unauthorized, await GetMeAsync(forged));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(refreshToken, forged)).Status);

        // Otherwise anyone could end a session by sending its token id in an unsigned token
        Assert.Equal(HttpStatusCode.OK, await GetMeAsync(accessToken));
    }

    private async Task<(string AccessToken, string RefreshToken)> LoginAsync(TestUser user)
    {
        using var client = fixture.CreateClient();
        using var response = await ApiFixture.LoginAsync(client, user.UserName, user.Password);
        var data = (await response.ReadJsonAsync()).GetProperty("data");
        return (data.GetProperty("accessToken").GetString()!, data.GetProperty("refreshToken").GetString()!);
    }

    private async Task<(HttpStatusCode Status, string AccessToken, string RefreshToken)> RefreshAsync(string refreshToken,
        string? accessToken = null)
    {
        using var client = CreateClient(accessToken);
        using var response = await client.SendJsonAsync("POST", "/api/authentication/refresh", new { refreshToken });
        var data = (await response.ReadJsonAsync()).GetProperty("data");
        return data.ValueKind == JsonValueKind.Null
            ? (response.StatusCode, "", "")
            : (response.StatusCode, data.GetProperty("accessToken").GetString()!,
                data.GetProperty("refreshToken").GetString()!);
    }

    private async Task<string> GetLoginErrorAsync(string userName, string password)
    {
        using var client = fixture.CreateClient();
        using var response = await ApiFixture.LoginAsync(client, userName, password);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<HttpStatusCode> GetMeAsync(string accessToken)
    {
        using var client = CreateClient(accessToken);
        using var response = await client.GetAsync("/api/user/me");
        return response.StatusCode;
    }

    private HttpClient CreateClient(string? accessToken)
    {
        var client = fixture.CreateClient();
        if (accessToken is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client;
    }

    /// <summary>A token like those of the previous version, which had no issue time.</summary>
    private string CreateToken(string userId, DateTime expires, string? key = null, string? tokenId = null)
    {
        var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key ?? fixture.Settings["Environment:JwtSettings:Key"]));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            fixture.Settings["Environment:JwtSettings:Issuer"],
            fixture.Settings["Environment:JwtSettings:Audience"],
            [
                new Claim(ClaimTypes.NameIdentifier, userId),
                new Claim(JwtRegisteredClaimNames.Jti, tokenId ?? Guid.NewGuid().ToString())
            ],
            expires: expires,
            signingCredentials: new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256)));
    }
}
