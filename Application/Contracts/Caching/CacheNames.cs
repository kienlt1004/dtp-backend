namespace Application.Contracts.Caching;

public static class CacheNames
{
    /// <summary>Key of the company list for admins.</summary>
    public const string Companies = "GetAllCompanies";

    /// <summary>Tag of the cached answers about tours for visitors who are not logged in.</summary>
    public const string PublicTours = "tours";
}
