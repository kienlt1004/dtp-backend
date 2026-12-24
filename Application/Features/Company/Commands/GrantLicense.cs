using Application.Common;
using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Contracts.EventBus;
using Application.Contracts.Persistence;
using Application.Messaging;
using Domain.Common;
using Domain.Enum;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application.Features.Company.Commands;

/// <summary>
/// The review of a company by an admin. For an approval, the link in the email confirms the address of the new account.
/// For a rejection, it leads to the form with which the company sends its data again.
/// </summary>
public record GrantLicenseCommand(Guid CompanyId, string ConfirmUrl, bool Accept = true, string? Reason = null)
    : IConfirmUrlRequest;

public class GrantLicenseValidator : AbstractValidator<GrantLicenseCommand>
{
    public GrantLicenseValidator()
    {
        When(x => !x.Accept, () =>
        {
            RuleFor(x => x.Reason)
                .NotEmpty().WithMessage("A reason is required to reject a company.")
                .Must(x => x is null || x.Trim().Length <= Domain.Entities.Company.MaxRejectionReasonLength)
                .WithMessage($"Reason must not exceed {Domain.Entities.Company.MaxRejectionReasonLength} characters.");
        });
    }
}

public class GrantLicenseCommandHandler(
    ICompanyRepository companyRepository,
    IUnitOfWork unitOfWork,
    IUserContextService userContext,
    IEventBus eventBus,
    TimeProvider clock,
    ILogger<GrantLicenseCommandHandler> logger,
    IAuthenticationService authenticationService)
    : IRequestHandler<GrantLicenseCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(GrantLicenseCommand request, CancellationToken cancellationToken)
    {
        try
        {
            return await unitOfWork.ExecuteAsync(() => ReviewAsync(request, cancellationToken), cancellationToken);
        }
        catch (Exception ex)
        {
            return ApiResponse<bool>.FromException(ex, logger);
        }
    }

    private async Task<ApiResponse<bool>> ReviewAsync(GrantLicenseCommand request, CancellationToken cancellationToken)
    {
        // The second of two admins waits here, and then sees what the first one decided
        var company = await companyRepository.LockCompanyAsync(request.CompanyId, cancellationToken)
                      ?? throw new NotFoundException("Company not found.");
        var oldStatus = company.Status;

        if (request.Accept) await ApproveAsync(company, request.ConfirmUrl, cancellationToken);
        else await RejectAsync(company, request.Reason!.Trim(), request.ConfirmUrl, cancellationToken);

        var (userId, newStatus) = (userContext.GetCurrentUserId(), company.Status);
        unitOfWork.AfterCommit(() =>
        {
            logger.LogInformation("User {UserId} reviewed company {CompanyId} and changed it from {OldStatus} to {NewStatus}",
                userId, request.CompanyId, oldStatus, newStatus);
            return Task.CompletedTask;
        });

        return request.Accept
            ? ApiResponse<bool>.SuccessResult(true, "Company Already Granted License")
            : ApiResponse<bool>.SuccessResult(false, "Company Lack Information To Accept License");
    }

    private async Task ApproveAsync(Domain.Entities.Company company, string confirmUrl, CancellationToken cancellationToken)
    {
        company.AcceptLicense(userContext.GetCurrentUserId(), clock.GetUtcNow());
        var result = await companyRepository.GrantCompanyAsync(company);
        var staff = result.Operator;

        await eventBus.PublishAsync(new UserCreated(
            staff.Name,
            staff.Email,
            staff.UserName,
            result.InitialPassword,
            company.Name,
            await authenticationService.GenerateConfirmUrl(staff.Email, confirmUrl, false)
        ), cancellationToken);

        logger.LogInformation("Queued the account email for user {UserId} of company {CompanyId}", staff.Id, company.Id);
    }

    private async Task RejectAsync(Domain.Entities.Company company, string reason, string confirmUrl,
        CancellationToken cancellationToken)
    {
        var token = ConfirmationToken.Create();
        var now = clock.GetUtcNow();
        var expiresAt = now + Domain.Entities.Company.ResubmissionLifetime;

        company.Reject(reason, userContext.GetCurrentUserId(), now, ConfirmationToken.Hash(token), expiresAt);
        await companyRepository.UpsertCompanyAsync(company);

        await eventBus.PublishAsync(new CompanyRejected(company.Name, company.Email, reason,
            ConfirmationToken.AppendTo(confirmUrl, token), expiresAt.ToVietnamTime()), cancellationToken);

        logger.LogInformation("Queued the rejection message for company {CompanyId}", company.Id);
    }
}
