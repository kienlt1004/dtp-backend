using System.Net;
using Api.IntegrationTests.Infrastructure;
using Application.Contracts.Persistence;
using Domain.Constants;
using Domain.DataModel;
using Domain.Entities;
using Domain.Enum;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class WalletOtpTests(ApiFixture fixture)
{
    private const string PngDataUri = "data:image/png;base64,";

    [Fact]
    public async Task Enrolment_returns_the_qr_code_only_to_the_caller()
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(ApplicationRole.TOURIST);
        using var _ = client;
        var uploads = fixture.Cloudinary.UploadedFileNames.Count;

        using var response = await client.GetAsync("/api/wallet/otp");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var body = (await response.Content.ReadAsStringAsync()).Trim('"');
        Assert.StartsWith(PngDataUri, body);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], Convert.FromBase64String(body[PngDataUri.Length..])[..4]);
        Assert.Equal(uploads, fixture.Cloudinary.UploadedFileNames.Count);
        Assert.False(await HasImageRowAsync(user.Id));
        Assert.NotNull((await fixture.GetUserAsync(user.Id)).OtpKey);
    }

    [Fact]
    public async Task Existing_key_is_replaced_only_with_its_current_code()
    {
        var (user, client) = await CreateEnrolledUserAsync();
        using var _ = client;
        var key = await GetKeyAsync(user.Id);

        Assert.Equal(HttpStatusCode.BadRequest, await EnrolAsync(client));
        Assert.Equal(HttpStatusCode.BadRequest, await EnrolAsync(client, WrongCode(key)));
        Assert.Equal(key, await GetKeyAsync(user.Id));

        Assert.Equal(HttpStatusCode.OK, await EnrolAsync(client, Code(key)));
        Assert.NotEqual(key, await GetKeyAsync(user.Id));
    }

    [Fact]
    public async Task Withdrawal_needs_a_valid_code_and_accepts_it_once()
    {
        var (user, client) = await CreateEnrolledUserAsync();
        using var _ = client;
        var key = await GetKeyAsync(user.Id);
        var code = Code(key);

        Assert.Equal(HttpStatusCode.BadRequest, (await WithdrawAsync(client, null)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await WithdrawAsync(client, WrongCode(key))).Status);
        Assert.Equal(100_000, await GetBalanceAsync(user.Id));

        Assert.Equal(HttpStatusCode.OK, (await WithdrawAsync(client, code)).Status);
        Assert.Equal(90_000, await GetBalanceAsync(user.Id));

        Assert.Equal(HttpStatusCode.BadRequest, (await WithdrawAsync(client, code)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, await EnrolAsync(client, code));
        Assert.Equal(90_000, await GetBalanceAsync(user.Id));
        Assert.Equal(key, await GetKeyAsync(user.Id));
    }

    [Fact]
    public async Task Withdrawal_without_a_wallet_gives_not_found()
    {
        var (user, client) = await CreateEnrolledUserAsync();
        using var _ = client;
        await fixture.ExecuteDbAsync(db => db.Wallets.Where(x => x.UserId == user.Id).ExecuteDeleteAsync());

        var refused = await WithdrawAsync(client, Code(await GetKeyAsync(user.Id)));

        Assert.Equal(HttpStatusCode.NotFound, refused.Status);
        Assert.False(await fixture.ExecuteDbAsync(db => db.ExternalTransaction.AnyAsync(x => x.UserId == user.Id)));
    }

    [Fact]
    public async Task Parallel_uses_of_one_code_succeed_once()
    {
        var (user, client) = await CreateEnrolledUserAsync();
        using var _ = client;
        var code = Code(await GetKeyAsync(user.Id));

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => WithdrawAsync(client, code)));

        Assert.Single(results, x => x.Status == HttpStatusCode.OK);
        Assert.Equal(90_000, await GetBalanceAsync(user.Id));
    }

    [Fact]
    public async Task Guessing_is_limited()
    {
        var (user, client) = await CreateEnrolledUserAsync();
        using var _ = client;
        var key = await GetKeyAsync(user.Id);

        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await WithdrawAsync(client, WrongCode(key))).Status);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await WithdrawAsync(client, Code(key))).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, await EnrolAsync(client, Code(key)));
        Assert.Equal(100_000, await GetBalanceAsync(user.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Key_from_a_public_qr_code_has_to_be_replaced(bool cloudinaryFails)
    {
        var (user, client) = await CreateEnrolledUserAsync();
        using var _ = client;
        var key = await GetKeyAsync(user.Id);
        await fixture.ExecuteDbAsync(async db =>
        {
            db.ImageUrls.Add(new ImageUrl(Guid.Parse(user.Id), "https://media.test/otp.png"));
            await db.SaveChangesAsync();
        });

        var refused = await WithdrawAsync(client, Code(key));
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
        Assert.Contains("set up OTP again", refused.Body);
        Assert.Equal(100_000, await GetBalanceAsync(user.Id));

        fixture.Cloudinary.FailDeletion = cloudinaryFails;
        try
        {
            Assert.Equal(HttpStatusCode.OK, await EnrolAsync(client));
        }
        finally
        {
            fixture.Cloudinary.FailDeletion = false;
        }

        var newKey = await GetKeyAsync(user.Id);
        Assert.NotEqual(key, newKey);
        Assert.False(await HasImageRowAsync(user.Id));
        Assert.Contains($"Otp/{user.Id}", fixture.Cloudinary.DeletedImages);
        Assert.Equal(HttpStatusCode.OK, (await WithdrawAsync(client, Code(newKey))).Status);
    }

    [Theory]
    [InlineData("accept", ExternalTransactionStatus.Done, 90_000)]
    [InlineData("reject", ExternalTransactionStatus.Rejected, 100_000)]
    public async Task Admin_decides_about_a_withdrawal_once(string decision, ExternalTransactionStatus status, int balance)
    {
        var (user, client) = await CreateEnrolledUserAsync();
        using var _ = client;
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;
        var money = await MoneySnapshot.TakeAsync(fixture);
        Assert.Equal(HttpStatusCode.OK, (await WithdrawAsync(client, Code(await GetKeyAsync(user.Id)))).Status);
        var id = await fixture.ExecuteDbAsync(db =>
            db.ExternalTransaction.Where(x => x.UserId == user.Id).Select(x => x.Id).SingleAsync());

        Assert.Equal(HttpStatusCode.NoContent, await DecideAsync(decision));
        Assert.Equal(balance, await GetBalanceAsync(user.Id));
        Assert.Equal(status, await GetStatusAsync());

        // Neither the same nor the opposite decision can follow, not even several at once
        var repeated = await Task.WhenAll(new[] { "accept", "reject", "reject", "accept" }.Select(DecideAsync));
        Assert.All(repeated, x => Assert.Equal(HttpStatusCode.Conflict, x));
        Assert.Equal(balance, await GetBalanceAsync(user.Id));
        Assert.Equal(status, await GetStatusAsync());
        await money.AssertBalancedAsync(fixture);

        async Task<HttpStatusCode> DecideAsync(string action)
        {
            using var response = await admin.SendJsonAsync("POST", $"/api/wallet/external-transaction/{id}/{action}",
                new { remark = "remark" });
            return response.StatusCode;
        }

        Task<ExternalTransactionStatus> GetStatusAsync() => fixture.ExecuteDbAsync(db =>
            db.ExternalTransaction.Where(x => x.Id == id).Select(x => x.Status).SingleAsync());
    }

    [Fact]
    public async Task Money_of_the_platform_cannot_be_withdrawn()
    {
        var pool = await GetPoolOwnerAsync();
        using var client = await fixture.CreateAuthenticatedClientAsync(pool);
        await fixture.FundAsync(pool.Id, 50_000);
        await EnrolAgainAsync(client, pool.Id);
        var balance = await GetBalanceAsync(pool.Id);
        var before = await CountAsync();

        var refused = await WithdrawAsync(client, Code(await GetKeyAsync(pool.Id)));

        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Contains("belongs to customers and companies", refused.Body);
        Assert.Equal(balance, await GetBalanceAsync(pool.Id));
        Assert.Equal(before, await CountAsync());

        Task<(int, int)> CountAsync() => fixture.ExecuteDbAsync(async db =>
            (await db.ExternalTransaction.CountAsync(x => x.UserId == pool.Id),
                await db.Transactions.CountAsync(x => x.Type == TransactionType.Withdraw && x.Wallet.UserId == pool.Id)));
    }

    [Theory]
    [InlineData(ApplicationRole.ADMIN)]
    [InlineData(ApplicationRole.OPERATOR)]
    public async Task Other_admins_and_companies_can_withdraw(string role)
    {
        var (user, client) = await CreateEnrolledUserAsync(role);
        using var _ = client;

        Assert.Equal(HttpStatusCode.OK, (await WithdrawAsync(client, Code(await GetKeyAsync(user.Id)))).Status);
        Assert.Equal(90_000, await GetBalanceAsync(user.Id));
    }

    [Fact]
    public async Task Earlier_withdrawal_from_the_platform_can_still_be_rejected()
    {
        var pool = await GetPoolOwnerAsync();
        await fixture.FundAsync(pool.Id, 50_000);
        var balance = await GetBalanceAsync(pool.Id);
        var id = Guid.Empty;
        await fixture.ExecuteInTransactionAsync(async db =>
        {
            var owner = await db.Users.Include(x => x.Wallet).SingleAsync(x => x.Id == pool.Id);
            var transaction = owner.Wallet.Withdraw(10_000);
            var request = owner.RequestWithdraw(transaction.TransactionCode, transaction.Amount, "Before the rule", "Bank", "1", "Name");
            db.ExternalTransaction.Add(request);
            await db.SaveChangesAsync();
            id = request.Id;
        });
        Assert.Equal(balance - 10_000, await GetBalanceAsync(pool.Id));
        using var admin = (await fixture.CreateLoggedInUserAsync(ApplicationRole.ADMIN)).Client;

        using var response = await admin.SendJsonAsync("POST", $"/api/wallet/external-transaction/{id}/reject", new { remark = "remark" });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(balance, await GetBalanceAsync(pool.Id));
    }

    private async Task<TestUser> GetPoolOwnerAsync()
    {
        await using var scope = fixture.CreateScope();
        var poolId = await scope.ServiceProvider.GetRequiredService<IUserRepository>().GetPoolWalletIdAsync();
        var owner = await fixture.ExecuteDbAsync(db => db.Users.AsNoTracking().SingleAsync(x => x.Wallet.Id == poolId));
        return new TestUser(owner.Id, owner.UserName!, owner.Email!, fixture.AdminPassword, ApplicationRole.ADMIN, null);
    }

    /// <summary>For the shared account, which can have a key from another test.</summary>
    private async Task EnrolAgainAsync(HttpClient client, string userId)
    {
        await fixture.ExecuteDbAsync(db => db.Users.Where(x => x.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.OtpKey, (string?)null)));
        Assert.Equal(HttpStatusCode.OK, await EnrolAsync(client));
    }

    private async Task<(TestUser User, HttpClient Client)> CreateEnrolledUserAsync(string role = ApplicationRole.TOURIST)
    {
        var (user, client) = await fixture.CreateLoggedInUserAsync(role);
        Assert.Equal(HttpStatusCode.OK, await EnrolAsync(client));
        await fixture.ExecuteDbAsync(db => db.Wallets.Where(x => x.UserId == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Balance, 100_000)));
        return (user, client);
    }

    private static string Code(string key) => new Totp(Base32Encoding.ToBytes(key)).ComputeTotp();

    /// <summary>A code that is not valid now or in the neighbouring time steps.</summary>
    private static string WrongCode(string key)
    {
        var totp = new Totp(Base32Encoding.ToBytes(key));
        var valid = Enumerable.Range(-2, 5).Select(x => totp.ComputeTotp(DateTime.UtcNow.AddSeconds(30 * x))).ToHashSet();
        return Enumerable.Range(0, 10).Select(x => x.ToString("D6")).First(x => !valid.Contains(x));
    }

    private static async Task<HttpStatusCode> EnrolAsync(HttpClient client, string? code = null)
    {
        using var response = await client.SendJsonAsync("GET", "/api/wallet/otp", null, Header(code));
        return response.StatusCode;
    }

    private static async Task<(HttpStatusCode Status, string Body)> WithdrawAsync(HttpClient client, string? code)
    {
        using var response = await client.SendJsonAsync("POST", "/api/wallet/withdraw",
            new { amount = 10_000, bankAccountNumber = "1", bankName = "Bank", bankAccount = "Name" }, Header(code));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static (string, string)[] Header(string? code) => code is null ? [] : [(ApplicationConst.XOtp, code)];

    private async Task<string> GetKeyAsync(string userId) => (await fixture.GetUserAsync(userId)).OtpKey!;

    private async Task<decimal> GetBalanceAsync(string userId) => (await fixture.GetUserAsync(userId)).Wallet.Balance;

    private Task<bool> HasImageRowAsync(string userId) =>
        fixture.ExecuteDbAsync(db => db.ImageUrls.AnyAsync(x => x.RefId == Guid.Parse(userId)));
}
