namespace Infrastructure.Common.Settings;

public class OutboxSettings
{
    /// <summary>32 bytes in Base64.</summary>
    public string EncryptionKey { get; set; } = string.Empty;

    /// <summary>How often the table is checked, and the delay before the first retry of a message.</summary>
    public int RetrySeconds { get; set; } = 5;

    /// <summary>How long sent messages are kept, without their payload.</summary>
    public int RetentionDays { get; set; } = 7;
}
