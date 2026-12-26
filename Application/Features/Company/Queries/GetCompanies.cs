using Application.Common;
using Application.Contracts.Caching;
using Application.Contracts.Persistence;
using Domain.Enum;
using MediatR;

namespace Application.Features.Company.Queries;

/// <param name="Status">Null for all companies.</param>
public record GetCompaniesQuery(CompanyStatus? Status = null) : IRequest<ApiResponse<IQueryable<CompanyDto>>>;

public class GetCompaniesQueryHandler(ICompanyRepository companyRepository, IRedisCacheService redisCache)
    : IRequestHandler<GetCompaniesQuery, ApiResponse<IQueryable<CompanyDto>>>
{
    public async Task<ApiResponse<IQueryable<CompanyDto>>> Handle(GetCompaniesQuery request,
        CancellationToken cancellationToken)
    {
        var cachedCompanyList = await redisCache.GetDataAsync<List<CompanyDto>>(CacheNames.Companies);
        if (cachedCompanyList != null)
        {
            return ApiResponse<IQueryable<CompanyDto>>.SuccessResult(Filter(cachedCompanyList, request.Status));
        }
        
        var companyDtos = await companyRepository.GetCompaniesAsync();
        
        await redisCache.SetDataAsync(CacheNames.Companies, companyDtos, TimeSpan.FromMinutes(10));
        return ApiResponse<IQueryable<CompanyDto>>.SuccessResult(Filter(companyDtos, request.Status));
    }

    /// <summary>After the cache, which always has all companies.</summary>
    private static IQueryable<CompanyDto> Filter(List<CompanyDto> companies, CompanyStatus? status) =>
        companies.Where(x => status is null || x.Status == status).AsQueryable();
}