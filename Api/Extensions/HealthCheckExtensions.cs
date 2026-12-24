using Api.Middlewares;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MySql.Data.MySqlClient;
using RabbitMQ.Client;
using StackExchange.Redis;

namespace Api.Extensions;

public static class HealthCheckExtensions
{
    public const string PathPrefix = "/health";

    private const string ReadyTag = "ready";
    private const int TimeoutSeconds = 3;

    public static IServiceCollection AddDependencyHealthChecks(this IServiceCollection services, IConfiguration configuration)
    {
        // A small pool of its own, so that hanging checks take no connections from requests
        var connectionString = new MySqlConnectionStringBuilder(
            configuration["Environment:ConnectionStrings:DefaultConnection"]!)
        {
            ConnectionTimeout = TimeoutSeconds,
            DefaultCommandTimeout = TimeoutSeconds,
            MinimumPoolSize = 0,
            MaximumPoolSize = 2
        }.ConnectionString;

        services.AddHealthChecks()
            .Add(CreateRegistration("mysql", HealthStatus.Unhealthy, (_, _) => Task.Run(async () =>
            {
                await using var connection = new MySqlConnection(connectionString);
                await connection.OpenAsync();
                await using var command = new MySqlCommand("SELECT 1", connection);
                await command.ExecuteScalarAsync();
            })))
            .Add(CreateRegistration("redis", HealthStatus.Unhealthy, (provider, _) =>
                provider.GetRequiredService<IConnectionMultiplexer>().GetDatabase().PingAsync()))
            // The outbox keeps the messages meanwhile, so the API stays in use
            .Add(CreateRegistration("rabbitmq", HealthStatus.Degraded, async (provider, cancellationToken) =>
            {
                await using var connection = await provider.GetRequiredService<ConnectionFactory>()
                    .CreateConnectionAsync(cancellationToken);
            }));
        return services;
    }

    public static void MapHealthEndpoints(this WebApplication app)
    {
        app.MapHealth("/live", _ => false);
        app.MapHealth("/ready", x => x.Tags.Contains(ReadyTag));
    }

    private static void MapHealth(this WebApplication app, string path, Func<HealthCheckRegistration, bool> predicate) =>
        app.MapHealthChecks(PathPrefix + path, new HealthCheckOptions
            {
                Predicate = predicate,
                ResponseWriter = WriteAsync
            })
            .AllowAnonymous()
            .DisableRateLimiting()
            .WithMetadata(new NoRequestTransactionAttribute());

    private static HealthCheckRegistration CreateRegistration(string name, HealthStatus failureStatus,
        Func<IServiceProvider, CancellationToken, Task> probe) =>
        new(name, provider => new DelegateHealthCheck(token => probe(provider, token)), failureStatus, [ReadyTag]);

    /// <summary>Names and states only. The reason is in the log.</summary>
    private static Task WriteAsync(HttpContext context, HealthReport report) => context.Response.WriteAsJsonAsync(new
    {
        status = report.Status.ToString(),
        checks = report.Entries.ToDictionary(x => x.Key, x => x.Value.Status.ToString())
    });

    private class DelegateHealthCheck(Func<CancellationToken, Task> probe) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
            try
            {
                // Not every client stops when it is asked to, so this also stops waiting for it
                await probe(timeout.Token).WaitAsync(timeout.Token);
                return HealthCheckResult.Healthy();
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                return new HealthCheckResult(context.Registration.FailureStatus, "Not reachable", ex);
            }
        }
    }
}
