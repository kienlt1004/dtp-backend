using Application.Common;
using Application.Contracts;
using Application.Contracts.Caching;
using Application.Contracts.Firebase;
using Application.Contracts.Persistence;
using Domain.Constants;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application.Features.Company.Commands;

public record CreateCompanyCommand(string Name, string Email, string Phone, string Address, string TaxCode, double? CommissionRate)
    : IRequest<ApiResponse<bool>>;

public class CreateCompanyValidator : AbstractValidator<CreateCompanyCommand>
{
    public CreateCompanyValidator(ICompanyRepository companyRepository, bool isAdmin)
    {
        var repository = companyRepository;

        RuleFor(x => x.Name)
            .MustAsync(async (name, cancellation) => await repository.IsNameFreeAsync(name))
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
            .MustAsync(async (email, cancellation) =>
                await repository.IsEmailFreeAsync(email))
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

public class CreateCompanyCommandHandler(ICompanyRepository companyRepository, IRedisCacheService redisCache, IFcmService fcmService,
    IUserContextService userContext, ILogger<CreateCompanyCommandHandler> logger)
    : IRequestHandler<CreateCompanyCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(CreateCompanyCommand request, CancellationToken cancellationToken)
    {
        const string cacheKey = "GetAllCompanies";
        // Companies register themselves, so only an admin may choose the commission
        var isAdmin = userContext.IsAdminRole();
        var validator = new CreateCompanyValidator(companyRepository, isAdmin);
        var validationResult = await validator.ValidateAsync(request, cancellationToken);

        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.Select(e => e.ErrorMessage).ToList();
            return ApiResponse<bool>.Failure("Validation failed", 400, errors);
        }

        try
        {
            var newCompany = new Domain.Entities.Company(request.Name, request.Email, request.Phone, request.TaxCode, request.Address,
                isAdmin ? request.CommissionRate!.Value : Domain.Entities.Company.DefaultCommissionRate);
  
            await companyRepository.UpsertCompanyAsync(newCompany);

            await redisCache.RemoveDataAsync(cacheKey);
            await fcmService.SendToRoleAsync(ApplicationRole.ADMIN, "Yêu cầu tạo công ty", $"Một công ty mới tên {request.Name} yêu cầu tạo được cấp phép.");
            return ApiResponse<bool>.SuccessResult(true, "Company created successfully");
        }
        catch (Exception ex)
        {
            return ApiResponse<bool>.FromException(ex, logger);
        }
    }
}