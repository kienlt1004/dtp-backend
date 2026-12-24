using System.Collections.Concurrent;
using System.Net;
using System.Text.RegularExpressions;
using Api.IntegrationTests.Infrastructure;
using Domain.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace Api.IntegrationTests;

[Collection(ApiCollection.Name)]
public class LoggingTests(ApiFixture fixture)
{
    [Fact]
    public async Task Request_line_has_the_route_and_the_trace_id_but_no_query()
    {
        var log = new ScopeRecorder();
        await using var factory = CreateFactory(log);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var id = Guid.NewGuid();

        using var response = await client.GetAsync($"/api/tour/{id}?token=secret-token");
        using var unknown = await client.GetAsync("/secret-path?token=secret-token");
        using var health = await client.GetAsync("/health/live");
        using var error = await client.SendJsonAsync("POST", "/api/authentication/confirmation");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var lines = log.Entries.Where(x => x.Message.Contains(" answered ")).ToList();
        var line = Assert.Single(lines, x => x.Message.StartsWith("GET api/Tour/{id} answered 404 in ", StringComparison.OrdinalIgnoreCase));
        Assert.Single(lines, x => x.Message.StartsWith("GET (no route) answered 404 in "));
        Assert.DoesNotContain(lines, x => x.Message.Contains("health") && x.Level > LogLevel.Debug);
        Assert.Matches("^00-[0-9a-f]{32}-[0-9a-f]{16}-", line.TraceId!);
        Assert.DoesNotContain("secret-", string.Join('\n', lines.Select(x => x.Message)));
        Assert.DoesNotContain("secret-token", string.Join('\n', log.Entries.Select(x => x.Message)));
    }

    [Fact]
    public async Task Personal_data_is_not_logged()
    {
        var log = new ScopeRecorder();
        await using var factory = CreateFactory(log);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var mark = $"mark{Guid.NewGuid():N}";
        var user = new
        {
            name = $"Name {mark}", address = mark, email = $"{mark}@example.test", userName = mark, phoneNumber = "0987654321",
            password = TestConfiguration.RandomPassword(), confirmUrl = "https://client.test/confirm"
        };

        using var registered = await client.SendJsonAsync("POST", "/api/authentication/register", user);
        using var again = await client.SendJsonAsync("POST", "/api/authentication/register", user);
        var token = TestData.GetConfirmationToken(factory.PublishedMessages
            .OfType<Application.Messaging.EmailConfirmed>().Single(x => x.Email == user.email).ConfirmUrl);
        using var confirmed = await client.SendJsonAsync("POST", "/api/authentication/confirmation", new { confirmationToken = token });
        // The database refuses it, and its message repeats the address
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<global::Infrastructure.Contexts.DtpDbContext>();
            db.Users.Add(new(mark, user.email, mark, mark, "1") { NormalizedUserName = mark.ToUpperInvariant() });
            var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Contains(mark, exception.InnerException!.Message, StringComparison.OrdinalIgnoreCase);
            var logger = scope.ServiceProvider.GetRequiredService<ILogger<LoggingTests>>();
            Assert.Equal(409, Application.Common.ApiResponse<bool>.FromException(exception, logger).StatusCode);
        }

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.OK),
            (registered.StatusCode, again.StatusCode, confirmed.StatusCode));
        var text = string.Join('\n', log.Entries.Select(x => x.Message));
        Assert.Contains("confirmed the email address", text);
        Assert.Contains("The database refused a change with error 1062", text);
        Assert.DoesNotContain(mark, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(user.phoneNumber, text);
    }

    [Fact]
    public async Task Console_writes_json_with_scopes_and_the_database_hides_parameters()
    {
        var services = fixture.Factory.Services;

        Assert.Equal(ConsoleFormatterNames.Json, services.GetRequiredService<IOptions<ConsoleLoggerOptions>>().Value.FormatterName);
        Assert.True(services.GetRequiredService<IOptions<JsonConsoleFormatterOptions>>().Value.IncludeScopes);
        await fixture.ExecuteDbAsync(db =>
        {
            Assert.NotEqual(true, db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()!.IsSensitiveDataLoggingEnabled);
            return Task.CompletedTask;
        });
    }

    /// <summary>Mistakes that the compiler accepts.</summary>
    [Theory]
    [InlineData(@"\.Log(Trace|Debug|Information|Warning|Error|Critical)\(\s*(\w+,\s*)?\$")]
    [InlineData(@"DateTime(Offset)?\.(Now|Today)\b|TimeZoneInfo\.Local\b|ToLocalTime\(")]
    [InlineData("EnableSensitiveDataLogging")]
    public void Source_does_not_contain(string pattern)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "dtp-backend.sln"))) root = root.Parent!;
        var files = new[] { "Api", "Application", "Domain", "Infrastructure" }
            .SelectMany(x => Directory.EnumerateFiles(Path.Combine(root.FullName, x), "*.cs", SearchOption.AllDirectories))
            .Where(x => !x.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin" or "Migrations"))
            .ToList();

        Assert.NotEmpty(files);
        Assert.Empty(files.Where(x => Regex.IsMatch(File.ReadAllText(x), pattern)));
    }

    private DtpWebApplicationFactory CreateFactory(ILoggerProvider log) => new(
        new Dictionary<string, string>(fixture.Settings) { ["Logging:LogLevel:Default"] = "Debug" },
        services => services.AddSingleton(log));

    private sealed class ScopeRecorder : ILoggerProvider, ILogger, ISupportExternalScope
    {
        private IExternalScopeProvider _scopes = null!;

        public ConcurrentQueue<(LogLevel Level, string Message, string? TraceId)> Entries { get; } = new();

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => _scopes.Push(state);
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            string? traceId = null;
            _scopes.ForEachScope((scope, _) =>
            {
                if (scope is Dictionary<string, object> values && values.TryGetValue("TraceId", out var value)) traceId = (string)value;
            }, 0);
            Entries.Enqueue((logLevel, $"{formatter(state, exception)} {exception}", traceId));
        }

        public void Dispose()
        {
        }
    }
}
