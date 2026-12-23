namespace Infrastructure.DataModelConfig;

/// <summary>
/// Accounts created by the Initial migration. The password behind these hashes is public, so
/// <see cref="Infrastructure.Services.SeedAccountInitializer"/> replaces them at startup.
/// The values must stay equal to the model snapshot, otherwise new migrations would rewrite the seeded rows.
/// </summary>
public static class LegacySeedAccounts
{
    public const string AdminId = "8e445865-a24d-4543-a6c6-9443d048cdb9";
    public const string OperatorId = "9e224968-33e4-4652-b7b7-8574d048cdb9";

    public const string AdminPasswordHash =
        "AQAAAAIAAYagAAAAEJe9w5HTSuux0JOZ8r9DbdgQKUFwe32qi+scw+517kJiBfYbSaaBvHytIRgo/ctKZw==";

    public const string OperatorPasswordHash =
        "AQAAAAIAAYagAAAAEHQZa0aHGyX23HRbmecFwDYZ2XZe3tKKir7wWD2uBjY4F0S3MF1QJQoVxmdPF7D6oA==";
}
