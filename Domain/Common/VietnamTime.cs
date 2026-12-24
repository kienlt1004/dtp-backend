namespace Domain.Common;

/// <summary>
/// The database holds two kinds of times. Technical ones, such as when a row was created, are in UTC and are read with
/// <see cref="DateTimeKind.Utc"/>. Tour dates and the expiry of vouchers are what a clock in Vietnam shows, and have
/// <see cref="DateTimeKind.Unspecified"/>. Business rules get the current moment as a <see cref="DateTimeOffset"/>.
/// </summary>
public static class VietnamTime
{
    /// <summary>Fixed, because Vietnam has no daylight saving time. So the server needs no time zone database.</summary>
    public static readonly TimeSpan Offset = TimeSpan.FromHours(7);

    public static readonly TimeZoneInfo Zone =
        TimeZoneInfo.CreateCustomTimeZone("Vietnam", Offset, "(UTC+07:00) Vietnam", "Vietnam");

    /// <summary>What a clock in Vietnam shows at this moment.</summary>
    public static DateTime ToVietnamTime(this DateTimeOffset moment) => moment.ToOffset(Offset).DateTime;

    /// <summary>
    /// What a clock in Vietnam shows at this UTC time. It also works inside database queries. Queries that clients can
    /// filter or sort need it, everywhere else the JSON converter does the same when the answer is written.
    /// </summary>
    public static DateTime FromUtc(DateTime utc) => DateTime.SpecifyKind(utc + Offset, DateTimeKind.Unspecified);

    public static DateTime ToUtc(DateTime vietnamTime) => DateTime.SpecifyKind(vietnamTime - Offset, DateTimeKind.Utc);
}
