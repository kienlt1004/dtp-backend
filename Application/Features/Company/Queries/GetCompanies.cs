using Application.Common;
using Application.Contracts.Caching;
using Application.Contracts.Persistence;
using MediatR;

namespace Application.Features.Company.Queries;

public record GetCompaniesQuery : IRequest<ApiResponse<IQueryable<CompanyDto>>>;

public class GetCompaniesQueryHandler(ICompanyRepository companyRepository, IRedisCacheService redisCache)
    : IRequestHandler<GetCompaniesQuery, ApiResponse<IQueryable<CompanyDto>>>
{
    public async Task<ApiResponse<IQueryable<CompanyDto>>> Handle(GetCompaniesQuery request,
        CancellationToken cancellationToken)
    {
        var cachedCompanyList = await redisCache.GetDataAsync<List<CompanyDto>>(CacheNames.Companies);
        if (cachedCompanyList != null)
        {
            return ApiResponse<IQueryable<CompanyDto>>.SuccessResult(cachedCompanyList.AsQueryable());
        }
        
        var companyDtos = await companyRepository.GetCompaniesAsync();
        
        await redisCache.SetDataAsync(CacheNames.Companies, companyDtos, TimeSpan.FromMinutes(10));
        return ApiResponse<IQueryable<CompanyDto>>.SuccessResult(companyDtos.AsQueryable());
    }
}