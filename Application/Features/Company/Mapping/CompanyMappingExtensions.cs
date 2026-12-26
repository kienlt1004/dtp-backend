using Application.Features.Company.Queries;

namespace Application.Features.Company.Mapping;

public static class CompanyMappingExtensions
{
    public static CompanyDetailDto MapToCompanyDetailDto(this Domain.Entities.Company entity,
        Dictionary<string, string> staffRoles, bool isInsider) =>
        new(
            entity.Id,
            entity.Name,
            isInsider ? entity.Phone : null,
            isInsider ? entity.Email : null,
            isInsider ? entity.TaxCode : null,
            entity.Address,
            entity.Licensed,
            isInsider ? entity.CommissionRate : null,
            entity.Staffs.Select(s => new StaffDto(
                s.Id.ToString(),
                s.Name,
                s.PhoneNumber ?? "N/A",
                s.Email ?? "N/A",
                staffRoles.GetValueOrDefault(s.Id) ?? "N/A"
            )).ToList(),
            entity.Tours.Select(t => new Tours(t.Id, t.Title)).ToList(),
            isInsider ? entity.Status : null,
            isInsider ? entity.RejectionReason : null,
            isInsider ? entity.ReviewedAt : null,
            isInsider ? entity.ReviewedBy : null
        );
}