namespace Domain.DataModel;

public class SystemSetting
{
    public Guid Id { get; set; }
    public SettingCode SettingCode { get; set; }
    public SettingKey SettingKey { get; set; }
    public long SettingValue { get; set; }

    /// <summary>Created by a migration, and used by the code when the row is missing.</summary>
    public static long DefaultValue(SettingKey key) => key switch
    {
        SettingKey.FreeCancellationPeriod => 1,
        SettingKey.NonRefundablePeriod => 3,
        SettingKey.CancelFee => 30,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null)
    };
}

public enum SettingCode
{
    Refund,
}

public enum SettingKey
{
    /// <summary>Days after booking in which a cancellation costs nothing.</summary>
    FreeCancellationPeriod,

    /// <summary>What the customer loses by cancelling later, in percent of the price.</summary>
    CancelFee,

    /// <summary>Days before the start of the tour in which nothing is refunded.</summary>
    NonRefundablePeriod,
}