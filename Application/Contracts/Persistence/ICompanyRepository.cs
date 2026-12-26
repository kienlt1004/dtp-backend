using Application.Features.Company.Queries;
using Domain.Entities;

namespace Application.Contracts.Persistence;

public record GrantedCompany(Company Company, User Operator, string InitialPassword);

public interface ICompanyRepository
{
    /// <summary>Saves an approved company and creates its operator.</summary>
    Task<GrantedCompany> GrantCompanyAsync(Company company);

    /// <summary>
    /// The company as it is now, tracked, or null when it does not exist or was deleted. Nobody else can change it until the
    /// transaction ends. Everything that changes a company needs this, because saving a copy that was read earlier could
    /// undo a review.
    /// </summary>
    Task<Company?> LockCompanyAsync(Guid id, CancellationToken cancellationToken = default);

    Task<Guid?> FindByResubmissionTokenAsync(string tokenHash);
    Task<List<CompanyDto>> GetCompaniesAsync();
    Task<Company?> GetCompanyAsync(Guid id, bool noTracking = true);
    Task<bool> UpsertCompanyAsync(Company company);
    Task<bool> IsNameFreeAsync(string name, Guid? exceptCompanyId = null);
    Task<string> GetNameByIdAsync(Guid id);
    Task<bool> IsEmailFreeAsync(string email, Guid? exceptCompanyId = null);
}