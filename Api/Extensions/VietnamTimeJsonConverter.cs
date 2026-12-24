using System.Text.Json;
using System.Text.Json.Serialization;
using Domain.Common;

namespace Api.Extensions;

/// <summary>
/// Clients send and get times as a clock in Vietnam shows them, without an offset. That is what they always got, and it
/// does not depend on the time zone of the server. A time that a client sends with an offset is converted.
/// </summary>
public class VietnamTimeJsonConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetDateTime();
        // Only without an offset is the text itself the result. With one, the reader may have converted to local time
        if (value.Kind == DateTimeKind.Unspecified) return value;

        var moment = reader.GetDateTimeOffset();
        // Some clients send the largest date for "never"
        return moment.UtcDateTime > DateTime.MaxValue - VietnamTime.Offset ? moment.DateTime : moment.ToVietnamTime();
    }

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Kind switch
        {
            DateTimeKind.Utc => VietnamTime.FromUtc(value),
            DateTimeKind.Local => new DateTimeOffset(value).ToVietnamTime(),
            _ => value
        });
}
