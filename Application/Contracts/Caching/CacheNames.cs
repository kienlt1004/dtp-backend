namespace Application.Contracts.Caching;

public static class CacheNames
{
    /// <summary>
    /// Key of the company list for admins. Change the number together with the fields of the list, so that no version reads
    /// what another one saved.
    /// </summary>
    public const string Companies = "GetAllCompanies:2";

    /// <summary>Tag of the cached answers about tours for visitors who are not logged in.</summary>
    public const string PublicTours = "tours";
}
