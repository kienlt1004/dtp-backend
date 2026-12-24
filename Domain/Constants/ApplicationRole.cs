namespace Domain.Constants;

public static class ApplicationRole
{
    public const string ADMIN = "Admin";
    public const string TOURIST = "Tourist";
    public const string MANAGER = "Manager";
    public const string OPERATOR = "Operator";

    public static readonly IReadOnlyList<string> All = [ADMIN, TOURIST, MANAGER, OPERATOR];
}