using Application.Features.Company.Queries;
using Domain.Entities;

namespace Application.Contracts.Persistence;

public record GrantedCompany(Company Company, User Operator, string InitialPassword);

public interface ICompanyRepository
{
    Task<GrantedCompany> GrantCompanyAsync(Guid id);
    Task<List<CompanyDto>> GetCompaniesAsync();
    Task<Company?> GetCompanyAsync(Guid id, bool noTracking = true);
    Task<bool> UpsertCompanyAsync(Company company);
    Task<bool> IsNameFreeAsync(string name, Guid? exceptCompanyId = null);
    Task<string> GetNameByIdAsync(Guid id);
    Task<bool> IsEmailFreeAsync(string email, Guid? exceptCompanyId = null);
}