using Domain.Enum;

namespace Application.Features.Company.Queries;

public record CompanyDto(
    Guid Id,
    string Name,
    string Phone,
    string Email,
    string TaxCode,
    string Address,
    bool Licensed,
    int Staff,
    int TourCount,
    double CommissionRate,
    bool IsDelete,
    CompanyStatus Status,
    string? RejectionReason,
    DateTime? ReviewedAt,
    string? ReviewedBy);

/// <summary>Contact data, commission, status and review are null for outsiders, because everyone can read a company.</summary>
public record CompanyDetailDto(
    Guid Id,
    string Name,
    string? Phone,
    string? Email,
    string? TaxCode,
    string Address,
    bool Licensed,
    double? CommissionRate,
    List<StaffDto> Staffs,
    List<Tours> Tours,
    CompanyStatus? Status,
    string? RejectionReason,
    DateTime? ReviewedAt,
    string? ReviewedBy);

public record Tours(Guid Id, string Title);

public record StaffDto(
    string Id,
    string Name,
    string Phone,
    string Email,
    string RoleName);