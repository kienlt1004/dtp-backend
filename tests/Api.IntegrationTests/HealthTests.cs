using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Api.IntegrationTests.Infrastructure;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class HealthTests(ApiFixture fixture)
{
    [Fact]
    public async Task Everything_is_healthy()
    {
        Assert.Equal((HttpStatusCode.OK, """{"status":"Healthy","checks":{}}"""), await GetAsync("live"));

        var (status, body) = await WaitForAsync("rabbitmq", "Healthy");
        Assert.Equal(HttpStatusCode.OK, status);
        AssertReport(body, "Healthy", mySql: "Healthy", redis: "Healthy", rabbitMq: "Healthy");
    }

    [Theory]
    [InlineData("mysql")]
    [InlineData("redis")]
    public async Task Api_is_not_ready_without_a_dependency_that_it_needs(string dependency)
    {
        await WaitForAsync(dependency, "Healthy");
        await (dependency == "mysql" ? fixture.PauseDatabaseAsync() : fixture.PauseRedisAsync());
        try
        {
            var watch = Stopwatch.StartNew();
            var (status, body) = await GetAsync("ready");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
            Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(8));
            AssertReport(body, "Unhealthy",
                mySql: dependency == "mysql" ? "Unhealthy" : "Healthy",
                redis: dependency == "redis" ? "Unhealthy" : "Healthy");
            Assert.Equal(HttpStatusCode.OK, (await GetAsync("live")).Status);
        }
        finally
        {
            await (dependency == "mysql" ? fixture.UnpauseDatabaseAsync() : fixture.UnpauseRedisAsync());
        }

        Assert.Equal(HttpStatusCode.OK, (await WaitForAsync(dependency, "Healthy")).Status);
    }

    [Fact]
    public async Task Api_stays_ready_when_rabbitmq_never_answers()
    {
        var settings = new Dictionary<string, string>(fixture.Settings) { ["Environment:RabbitMQ:Port"] = "1" };
        await using var factory = new DtpWebApplicationFactory(settings);
        using var client = factory.CreateClient();

        var (status, body) = await GetAsync("ready", client);

        Assert.Equal(HttpStatusCode.OK, status);
        AssertReport(body, "Degraded", mySql: "Healthy", redis: "Healthy", rabbitMq: "Degraded");
    }

    [Fact]
    public async Task Lost_connection_to_rabbitmq_is_noticed()
    {
        await WaitForAsync("rabbitmq", "Healthy");
        await fixture.PauseBrokerAsync();
        try
        {
            var (status, _) = await WaitForAsync("rabbitmq", "Degraded");
            Assert.Equal(HttpStatusCode.OK, status);
        }
        finally
        {
            await fixture.UnpauseBrokerAsync();
        }

        await WaitForAsync("rabbitmq", "Healthy");
    }

    [Fact]
    public async Task Probes_over_http_are_not_redirected()
    {
        var settings = new Dictionary<string, string>(fixture.Settings) { ["https_port"] = "443" };
        await using var factory = new DtpWebApplicationFactory(settings);
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("http://localhost") });

        using var other = await client.GetAsync("/api/system");

        Assert.Equal(HttpStatusCode.TemporaryRedirect, other.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("live", client)).Status);
    }

    private async Task<(HttpStatusCode Status, string Body)> WaitForAsync(string check, string state)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var (status, body) = await GetAsync("ready");
            if (Read(body).GetProperty("checks").GetProperty(check).GetString() == state) return (status, body);

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), $"{check} is not {state}: {body}");
            await Task.Delay(500);
        }
    }

    private async Task<(HttpStatusCode Status, string Body)> GetAsync(string path, HttpClient? client = null)
    {
        using var own = client is null ? fixture.CreateClient() : null;
        using var response = await (client ?? own)!.GetAsync($"/health/{path}");
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Also checks that nothing else is in the answer, and that each dependency is checked once.</summary>
    private static void AssertReport(string body, string status, string mySql, string redis, string? rabbitMq = null)
    {
        var json = Read(body);
        var checks = json.GetProperty("checks").EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetString());

        Assert.Equal(["status", "checks"], json.EnumerateObject().Select(x => x.Name));
        Assert.Equal(["mysql", "rabbitmq", "redis"], checks.Keys.Order());
        Assert.Equal((status, mySql, redis), (json.GetProperty("status").GetString(), checks["mysql"], checks["redis"]));
        if (rabbitMq is not null) Assert.Equal(rabbitMq, checks["rabbitmq"]);
    }

    private static JsonElement Read(string body) => JsonDocument.Parse(body).RootElement;
}
