using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Entities;
using Infrastructure.Contexts;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.MySql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

namespace Api.IntegrationTests.Infrastructure;

public record TestUser(string Id, string UserName, string Email, string Password, string Role, Guid? CompanyId);

[CollectionDefinition(Name)]
public class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "Api";
}

/// <summary>
/// Starts MySQL, Redis and RabbitMQ once for all tests, applies the migrations, then starts the API.
/// Tests share the database: create your own users and data, and do not count rows in shared tables.
/// </summary>
public class ApiFixture : IAsyncLifetime
{
    private readonly MySqlContainer _mySql = new MySqlBuilder("mysql:8.0")
        .WithTmpfsMount("/var/lib/mysql")
        .WithCommand("--skip-log-bin", "--innodb-flush-log-at-trx-commit=0")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder("redis:7-alpine").Build();

    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder("rabbitmq:3.13-alpine")
        .WithUsername("test")
        .WithPassword("test")
        .Build();

    public DtpWebApplicationFactory Factory { get; private set; } = null!;
    public RecordingFcmService Fcm => Factory.Fcm;
    public RecordingCloudinaryService Cloudinary => Factory.Cloudinary;
    public RecordingPaymentGateway Payments => Factory.Payments;
    public TestClock Clock => Factory.Clock;
    public QueryRecorder Queries => Factory.Queries;
    public Dictionary<string, string> Settings { get; private set; } = null!;
    public string AdminPassword { get; } = TestConfiguration.RandomPassword();

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_mySql.StartAsync(), _redis.StartAsync(), _rabbitMq.StartAsync());

        // Program reads SystemSetting from the database while starting, so the schema has to exist first
        await using (var context = AppDbContextFactory.CreateDbContext(_mySql.GetConnectionString()))
        {
            await context.Database.MigrateAsync();
        }

        var settings = TestConfiguration.Create();
        settings["Environment:ConnectionStrings:DefaultConnection"] = _mySql.GetConnectionString();
        settings["Environment:Redis:Endpoint"] = _redis.GetConnectionString();
        settings["Environment:RabbitMQ:Host"] = _rabbitMq.Hostname;
        settings["Environment:RabbitMQ:Port"] = _rabbitMq.GetMappedPublicPort(5672).ToString();
        settings["Environment:RabbitMQ:Username"] = "test";
        settings["Environment:RabbitMQ:Password"] = "test";
        settings["Environment:SeedAdmin:Password"] = AdminPassword;

        Settings = settings;
        Factory = new DtpWebApplicationFactory(settings);
        _ = Factory.Server;
    }

    public async Task DisposeAsync()
    {
        if (Factory != null) await Factory.DisposeAsync();
        await Task.WhenAll(
            _mySql.DisposeAsync().AsTask(),
            _redis.DisposeAsync().AsTask(),
            _rabbitMq.DisposeAsync().AsTask());
    }

    /// <summary>The broker stops answering but keeps its connections and port, as with a network failure.</summary>
    public Task PauseBrokerAsync() => _rabbitMq.PauseAsync();

    public Task UnpauseBrokerAsync() => _rabbitMq.UnpauseAsync();

    public Task PauseDatabaseAsync() => _mySql.PauseAsync();

    public Task UnpauseDatabaseAsync() => _mySql.UnpauseAsync();

    public Task PauseRedisAsync() => _redis.PauseAsync();

    public Task UnpauseRedisAsync() => _redis.UnpauseAsync();

    public HttpClient CreateClient() => Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    /// <summary>Client that sends a token obtained from the real login endpoint.</summary>
    public async Task<HttpClient> CreateAuthenticatedClientAsync(TestUser user)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await GetTokenAsync(user.UserName, user.Password));
        return client;
    }

    /// <summary>Creates a user with the role and returns a logged in client for it.</summary>
    public async Task<(TestUser User, HttpClient Client)> CreateLoggedInUserAsync(string role, Guid? companyId = null)
    {
        var user = await CreateUserAsync(role, companyId);
        return (user, await CreateAuthenticatedClientAsync(user));
    }

    public async Task<string> GetTokenAsync(string userName, string password)
    {
        using var client = CreateClient();
        using var response = await LoginAsync(client, userName, password);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"Login failed with {(int)response.StatusCode}: {body}");

        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("data").GetProperty("accessToken").GetString()!;
    }

    public static Task<HttpResponseMessage> LoginAsync(HttpClient client, string userName, string password) =>
        client.PostAsJsonAsync("/api/authentication/login", new { userName, password });

    public async Task<TestUser> CreateUserAsync(string role, Guid? companyId = null, bool emailConfirmed = true)
    {
        var userName = $"user{Guid.NewGuid():N}";
        var email = $"{userName}@example.test";
        var password = TestConfiguration.RandomPassword();

        await using var scope = CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var user = new User(userName, email, "Test User", "1 Test Street", "0912345678")
        {
            EmailConfirmed = emailConfirmed
        };
        if (companyId.HasValue) user.AssignCompany(companyId.Value);

        AssertSucceeded(await userManager.CreateAsync(user, password));
        AssertSucceeded(await userManager.AddToRoleAsync(user, role));

        return new TestUser(user.Id, userName, email, password, role, companyId);
    }

    public async Task<Guid> CreateCompanyAsync()
    {
        var name = $"company{Guid.NewGuid():N}";
        var company = new Company(name, $"{name}@example.test", "0912345678", name[..20], "1 Test Street", 10);
        company.AcceptLicense(null, DateTimeOffset.UtcNow);

        await ExecuteDbAsync(async db =>
        {
            db.Companies.Add(company);
            await db.SaveChangesAsync();
        });
        return company.Id;
    }

    public AsyncServiceScope CreateScope() => Factory.Services.CreateAsyncScope();

    public async Task ExecuteDbAsync(Func<DtpDbContext, Task> action)
    {
        await using var scope = CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<DtpDbContext>());
    }

    public async Task<T> ExecuteDbAsync<T>(Func<DtpDbContext, Task<T>> action)
    {
        await using var scope = CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<DtpDbContext>());
    }

    private static void AssertSucceeded(IdentityResult result) =>
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(x => x.Description)));
}
