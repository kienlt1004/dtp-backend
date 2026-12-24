using Domain.Common;

namespace Api.IntegrationTests.Infrastructure;

/// <summary>
/// The clock of the business rules. It shows the real time until a test sets it. Sessions, the outbox and Hangfire use
/// the clock of the system.
/// </summary>
public class TestClock : TimeProvider
{
    private DateTimeOffset? _now;

    /// <summary>Far away from Vietnam, so that code which uses the local time of the server is noticed.</summary>
    public override TimeZoneInfo LocalTimeZone { get; } =
        TimeZoneInfo.CreateCustomTimeZone("Test", TimeSpan.FromHours(-11), "Test", "Test");

    public DateTime VietnamNow => GetUtcNow().ToVietnamTime();
    public DateTime VietnamToday => VietnamNow.Date;

    public override DateTimeOffset GetUtcNow() => _now ?? base.GetUtcNow();

    /// <summary>Stops the clock at this time in Vietnam. Dispose the result to go back to the real time.</summary>
    public IDisposable StopAt(DateTime vietnamTime)
    {
        _now = new DateTimeOffset(DateTime.SpecifyKind(vietnamTime, DateTimeKind.Unspecified), VietnamTime.Offset);
        return new Running(this);
    }

    private sealed class Running(TestClock clock) : IDisposable
    {
        public void Dispose() => clock._now = null;
    }
}
