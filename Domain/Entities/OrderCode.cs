using Domain.Extensions;

namespace Domain.Entities;

/// <summary>
/// A code that identifies something to pay at PayOS. Bookings and deposits both take theirs from this table, so its
/// primary key keeps a code from ever meaning two things.
/// </summary>
public class OrderCode
{
    public long Code { get; private set; }

    private OrderCode()
    {
    }

    public OrderCode(long code) => Code = code;

    /// <summary>The code is random. Check that it is free, see <see cref="StringExtensions.GenerateOrderCode"/>.</summary>
    public static OrderCode Generate() => new(StringExtensions.GenerateOrderCode().ToLong());
}
