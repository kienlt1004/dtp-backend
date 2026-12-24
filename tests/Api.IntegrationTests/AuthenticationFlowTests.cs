using System.Net;
using System.Net.Http.Json;
using Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class AuthenticationFlowTests(ApiFixture fixture)
{
    [Fact]
    public async Task Register_confirm_and_login()
    {
        using var client = fixture.CreateClient();
        var userName = $"user{Guid.NewGuid():N}";
        var email = $"{userName}@example.test";
        var password = TestConfiguration.RandomPassword();

        using var register = await client.PostAsJsonAsync("/api/authentication/register", new
        {
            name = "New User",
            address = "1 Test Street",
            email,
            userName,
            phoneNumber = "0912345678",
            password,
            confirmUrl = "https://client.test/confirm"
        });
        Assert.Equal(HttpStatusCode.OK, register.StatusCode);

        using var loginBeforeConfirm = await ApiFixture.LoginAsync(client, userName, password);
        Assert.Equal(HttpStatusCode.BadRequest, loginBeforeConfirm.StatusCode);

        var confirmationToken = await fixture.ExecuteDbAsync(db =>
            db.Users.Where(x => x.Email == email).Select(x => x.SecureToken).SingleAsync());
        using var confirm = await client.PostAsJsonAsync("/api/authentication/confirmation", new { confirmationToken });
        Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);

        Assert.NotEmpty(await fixture.GetTokenAsync(userName, password));
    }
}
