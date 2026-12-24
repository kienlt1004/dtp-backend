using Application.Common;
using Application.Contracts;
using Application.Contracts.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application.Features.Company.Commands;

public record UpdateCompanyCommand(Guid Id, string Name, string Email, string Phone, string Address, string TaxCode, double? CommissionRate)
    : IRequest<ApiResponse<bool>>;

public class UpdateCompanyValidator : AbstractValidator<UpdateCompanyCommand>
{
    public UpdateCompanyValidator(ICompanyRepository companyRepository, bool isAdmin)
    {
        var repository = companyRepository;
        
        RuleFor(x => x.Name)
            .MustAsync(async (command, name, cancellation) => await repository.IsNameFreeAsync(name, command.Id))
            .WithMessage("Company with this name already exists.")
            .NotEmpty().WithMessage("Name is required.")
            .MaximumLength(100).WithMessage("Name must not exceed 100 characters.");
        
        RuleFor(x => x.CommissionRate)
            .NotNull().WithMessage("Commission Rate is required.")
            .InclusiveBetween(0, 100).WithMessage("Commission Rate must be between 0 and 100.")
            .When(_ => isAdmin);
        
        RuleFor(x => x.Address)
            .NotEmpty().WithMessage("Address is required.")
            .MaximumLength(100).WithMessage("Address must not exceed 100 characters.");

        RuleFor(x => x.Email)
            .MustAsync(async (command, email, cancellation) => await repository.IsEmailFreeAsync(email, command.Id))
            .WithMessage("Company with this email already exists.")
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

public class UpdateCompanyCommandHandler(ICompanyRepository companyRepository, IUserContextService userContext,
    ILogger<UpdateCompanyCommandHandler> logger)
    : IRequestHandler<UpdateCompanyCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(UpdateCompanyCommand request, CancellationToken cancellationToken)
    {
        var isAdmin = userContext.IsAdminRole();
        if (!isAdmin && !(userContext.IsOperatorRole() && userContext.CanAccessCompany(request.Id)))
        {
            return ApiResponse<bool>.Failure(CompanyAccess.ForbiddenMessage, 403);
        }

        var validator = new UpdateCompanyValidator(companyRepository, isAdmin);
        var validationResult = await validator.ValidateAsync(request, cancellationToken);

        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.Select(e => e.ErrorMessage).ToList();
            return ApiResponse<bool>.Failure("Validation failed", 400, errors);
        }

        var company = await companyRepository.GetCompanyAsync(request.Id);

        if (company == null)
        {
            return ApiResponse<bool>.Failure("Company not found", 404);
        }

        try
        {
            company.UpdateDetails(request.Name, request.Email, request.Phone, request.Address, request.TaxCode,
                isAdmin ? request.CommissionRate!.Value : company.CommissionRate);
            await companyRepository.UpsertCompanyAsync(company);
            return ApiResponse<bool>.SuccessResult(true, "Company updated successfully");
        }
        catch (Exception ex)
        {
            return ApiResponse<bool>.FromException(ex, logger);
        }
    }
}