using Application.Common;
using Application.Contracts.Firebase;
using Application.Contracts.Persistence;
using Domain.Constants;
using Domain.Enum;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application.Features.Company.Commands;

/// <summary>
/// A rejected company corrects its data and waits for a review again. It has no account yet, so the secret from the
/// rejection email proves who it is.
/// </summary>
public record ResubmitCompanyCommand(string ConfirmationToken, string Name, string Email, string Phone, string Address, string TaxCode)
    : IRequest<ApiResponse<bool>>;

/// <summary>
/// Whether the name and the email are free is checked by the handler, once the link is known to be valid. So nobody learns
/// here which companies exist.
/// </summary>
public class ResubmitCompanyValidator : AbstractValidator<ResubmitCompanyCommand>
{
    public ResubmitCompanyValidator()
    {
        RuleFor(x => x.ConfirmationToken)
            .NotEmpty().WithMessage("Confirmation token is required.");

        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Name is required.")
            .MaximumLength(100).WithMessage("Name must not exceed 100 characters.");

        RuleFor(x => x.Address)
            .NotEmpty().WithMessage("Address is required.")
            .MaximumLength(100).WithMessage("Address must not exceed 100 characters.");

        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email is required.")
            .EmailAddress().WithMessage("A valid email is required.");

        RuleFor(x => x.Phone)
            .NotEmpty().WithMessage("Phone is required.")
            .Matches(@"^(0|\+84)(3|5|7|8|9)[0-9]{8}$").WithMessage("A valid Vietnamese phone number is required.");

        RuleFor(x => x.TaxCode)
            .NotEmpty().WithMessage("Tax Code is required.")
            .MaximumLength(20).WithMessage("Tax Code must not exceed 20 characters.");
    }
}

public class ResubmitCompanyCommandHandler(
    ICompanyRepository companyRepository,
    IUnitOfWork unitOfWork,
    IFcmService fcmService,
    TimeProvider clock,
    ILogger<ResubmitCompanyCommandHandler> logger)
    : IRequestHandler<ResubmitCompanyCommand, ApiResponse<bool>>
{
    // The same for a wrong, used, expired and replaced link, and for a company that was approved or deleted
    private const string InvalidLinkMessage = "This link is invalid or has expired";

    public async Task<ApiResponse<bool>> Handle(ResubmitCompanyCommand request, CancellationToken cancellationToken)
    {
        try
        {
            return await unitOfWork.ExecuteAsync(() => ResubmitAsync(request, cancellationToken), cancellationToken);
        }
        catch (Exception ex)
        {
            return ApiResponse<bool>.FromException(ex, logger);
        }
    }

    private async Task<ApiResponse<bool>> ResubmitAsync(ResubmitCompanyCommand request, CancellationToken cancellationToken)
    {
        var tokenHash = ConfirmationToken.Hash(ConfirmationToken.Normalize(request.ConfirmationToken));
        var companyId = await companyRepository.FindByResubmissionTokenAsync(tokenHash);
        if (companyId is null) return ApiResponse<bool>.Failure(InvalidLinkMessage);

        var company = await companyRepository.LockCompanyAsync(companyId.Value, cancellationToken);
        if (company is null || !company.CanResubmitWith(tokenHash, clock.GetUtcNow()))
            return ApiResponse<bool>.Failure(InvalidLinkMessage);

        var errors = new List<string>();
        if (!await companyRepository.IsNameFreeAsync(request.Name, company.Id))
            errors.Add("Company with this name already exists.");
        if (!await companyRepository.IsEmailFreeAsync(request.Email, company.Id))
            errors.Add("Company with this email already exists.");
        if (errors.Count > 0) return ApiResponse<bool>.Failure("Validation failed", 400, errors);

        company.Resubmit(request.Name, request.Email, request.Phone, request.Address, request.TaxCode);
        await companyRepository.UpsertCompanyAsync(company);

        unitOfWork.AfterCommit(() =>
        {
            logger.LogInformation("Company {CompanyId} was submitted again and changed from {OldStatus} to {NewStatus}",
                companyId, CompanyStatus.Rejected, CompanyStatus.Pending);
            return fcmService.SendToRoleAsync(ApplicationRole.ADMIN, "Hồ sơ công ty được nộp lại",
                $"Công ty {request.Name} đã sửa hồ sơ và chờ được cấp phép.");
        });
        return ApiResponse<bool>.SuccessResult(true, "Company submitted again");
    }
}
