using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using Application.Features.Company.Mapping;
using Domain.Entities;
using MediatR;
using Microsoft.AspNetCore.Identity;

namespace Application.Features.Company.Queries;

public record GetCompanyQuery(Guid Id) : IRequest<ApiResponse<CompanyDetailDto>>;

public class GetCompanyQueryHandler : IRequestHandler<GetCompanyQuery, ApiResponse<CompanyDetailDto>>
{
    private readonly ICompanyRepository _companyRepository;
    private readonly UserManager<User> _userManager;

    private readonly IUserContextService _userContextService;

    public GetCompanyQueryHandler(ICompanyRepository companyRepository, UserManager<User> userManager,
        IUserContextService userContextService)
    {
        _userContextService = userContextService;
        _companyRepository = companyRepository;
        _userManager = userManager;
    }

    public async Task<ApiResponse<CompanyDetailDto>> Handle(GetCompanyQuery request,
        CancellationToken cancellationToken)
    {
        var result = await _companyRepository.GetCompanyAsync(request.Id);

        // The endpoint is public, but everything about the staff, the contact, the money and the review is only for admins
        // and members of the company. For others, a company that is not approved does not exist
        var isInsider = _userContextService.CanAccessCompany(result?.Id);
        if (result == null || (!isInsider && !result.Licensed))
        {
            return ApiResponse<CompanyDetailDto>.Failure("Company not found", 404);
        }

        if (!isInsider)
        {
            result.Staffs.Clear();
        }

        var staffRoles = new Dictionary<string, string>();
        foreach (var staff in result.Staffs)
        {
            var roles = await _userManager.GetRolesAsync(staff);
            staffRoles[staff.Id] = roles.FirstOrDefault();
        }

        return ApiResponse<CompanyDetailDto>.SuccessResult(result.MapToCompanyDetailDto(staffRoles, isInsider));
    }
}