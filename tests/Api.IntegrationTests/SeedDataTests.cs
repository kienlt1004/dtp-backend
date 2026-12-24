using System.Net;
using System.Net.Http.Headers;
using Api.IntegrationTests.Infrastructure;
using Domain.Entities;
using Infrastructure.Contexts;
using Infrastructure.DataModelConfig;
using Infrastructure.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class MigrationTests(ApiFixture fixture)
{
    /// <summary>
    /// Compares the model with the migration snapshot, the way "dotnet ef migrations add" does. This includes the seed
    /// data: a difference there would make the next migration delete and recreate seeded users, wallets and transactions.
    /// </summary>
    [Fact]
    public void Model_has_no_changes_without_a_migration()
    {
        using var context = new AppDbContextFactory().CreateDbContext([]);
        var snapshot = (IMutableModel)context.GetService<IMigrationsAssembly>().ModelSnapshot!.Model;
        var snapshotModel = context.GetService<IModelRuntimeInitializer>().Initialize(snapshot.FinalizeModel());

        var differences = context.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshotModel.GetRelationalModel(),
            context.GetService<IDesignTimeModel>().Model.GetRelationalModel());

        Assert.Empty(differences.Select(x => x.GetType().Name));
    }

    /// <summary>The fixture only runs the migrations, and the API reads SystemSetting while it starts.</summary>
    [Fact]
    public async Task Api_starts_on_a_database_built_from_the_migrations()
    {
        using var client = fixture.CreateClient();

        using var response = await client.GetAsync("/api/system");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(await fixture.ExecuteDbAsync(db => db.Database.GetPendingMigrationsAsync()));
    }
}

[Collection(ApiCollection.Name)]
public class SeedAccountTests(ApiFixture fixture)
{
    private const string AdminUserName = "dtpAdmin";
    private const string OperatorUserName = "operator";

    [Fact]
    public async Task Configured_admin_password_replaces_the_seeded_one_at_startup()
    {
        Assert.NotEqual(LegacySeedAccounts.AdminPasswordHash, await GetHashAsync(LegacySeedAccounts.AdminId));
        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(AdminUserName, fixture.AdminPassword));
    }

    [Theory]
    [InlineData(LegacySeedAccounts.AdminId, AdminUserName, LegacySeedAccounts.AdminPasswordHash)]
    [InlineData(LegacySeedAccounts.OperatorId, OperatorUserName, LegacySeedAccounts.OperatorPasswordHash)]
    public async Task Legacy_seeded_password_cannot_log_in(string userId, string userName, string legacyHash)
    {
        // The legacy password is deliberately not in the source. Login only checks the stored hash,
        // so removing the legacy hash is what makes that password unusable.
        var original = await GetHashAsync(userId);
        try
        {
            await SetHashAsync(userId, legacyHash);
            await RunInitializerAsync();

            Assert.Null(await GetHashAsync(userId));
            Assert.Equal(HttpStatusCode.BadRequest, await LoginStatusAsync(userName, "Any-password-1"));
        }
        finally
        {
            await SetHashAsync(userId, original);
        }
    }

    [Fact]
    public async Task Locked_account_is_recovered_by_configuring_a_password_later()
    {
        var password = TestConfiguration.RandomPassword();
        await SetHashAsync(LegacySeedAccounts.OperatorId, null);

        await RunInitializerAsync((SeedAccountInitializer.OperatorPasswordKey, password));

        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(OperatorUserName, password));
    }

    [Fact]
    public async Task Securing_a_seeded_account_ends_its_sessions()
    {
        var password = TestConfiguration.RandomPassword();
        await SetHashAsync(LegacySeedAccounts.OperatorId, new PasswordHasher<User>().HashPassword(null!, password));
        using var client = fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await fixture.GetTokenAsync(OperatorUserName, password));
        using var before = await client.GetAsync("/api/user/me");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        await SetHashAsync(LegacySeedAccounts.OperatorId, LegacySeedAccounts.OperatorPasswordHash);
        await RunInitializerAsync();

        using var after = await client.GetAsync("/api/user/me");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task Password_that_was_already_changed_is_kept()
    {
        var password = TestConfiguration.RandomPassword();
        await SetHashAsync(LegacySeedAccounts.OperatorId, new PasswordHasher<User>().HashPassword(null!, password));

        await RunInitializerAsync((SeedAccountInitializer.OperatorPasswordKey, TestConfiguration.RandomPassword()));

        Assert.Equal(HttpStatusCode.OK, await LoginStatusAsync(OperatorUserName, password));
    }

    [Fact]
    public async Task Weak_configured_password_is_rejected_without_showing_it()
    {
        await SetHashAsync(LegacySeedAccounts.OperatorId, LegacySeedAccounts.OperatorPasswordHash);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunInitializerAsync((SeedAccountInitializer.OperatorPasswordKey, "weakvalue")));

        Assert.Contains(SeedAccountInitializer.OperatorPasswordKey, error.Message);
        Assert.DoesNotContain("weakvalue", error.Message);
        await RunInitializerAsync();
    }

    private async Task RunInitializerAsync(params (string Key, string Value)[] settings)
    {
        await using var scope = fixture.CreateScope();
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(x => x.Key, x => (string?)x.Value))
            .Build();
        await ActivatorUtilities.CreateInstance<SeedAccountInitializer>(scope.ServiceProvider, configuration)
            .SecureLegacyAccountsAsync();
    }

    private Task<string?> GetHashAsync(string userId) => fixture.ExecuteDbAsync(db =>
        db.Users.Where(x => x.Id == userId).Select(x => x.PasswordHash).SingleAsync());

    private Task SetHashAsync(string userId, string? hash) => fixture.ExecuteDbAsync(db =>
        db.Users.Where(x => x.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(x => x.PasswordHash, hash)));

    private async Task<HttpStatusCode> LoginStatusAsync(string userName, string password)
    {
        using var client = fixture.CreateClient();
        using var response = await ApiFixture.LoginAsync(client, userName, password);
        return response.StatusCode;
    }
}
