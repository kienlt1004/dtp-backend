using Application.Common;
using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Contracts.EventBus;
using Application.Contracts.Persistence;
using Application.Messaging;
using Domain.Constants;
using Domain.Entities;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application.Features.Users.Commands;

public record CreateUserCommand(
    string Name,
    string UserName,
    string Email,
    string Address,
    string? RoleName,
    string PhoneNumber,
    Guid CompanyId,
    string ConfirmUrl)
    : IConfirmUrlRequest;

public class CreateUserValidator : AbstractValidator<CreateUserCommand>
{
    public CreateUserValidator(bool isAdmin)
    {
        RuleFor(x => x.UserName)
            .MaximumLength(100).WithMessage("UserName must not exceed 100 characters")
            .NotEmpty().WithMessage("UserName is required");

        RuleFor(x => x.Name)
            .MaximumLength(100).WithMessage("Name must not exceed 100 characters")
            .NotEmpty().WithMessage("Name is required");

        RuleFor(x => x.Email)
            .MaximumLength(100).WithMessage("Email must not exceed 100 characters")
            .NotEmpty().EmailAddress().WithMessage("Email is required");

        RuleFor(x => x.PhoneNumber)
            .NotEmpty().WithMessage("Phone is required.")
            .Matches(@"^(0|\+84)(3|5|7|8|9)[0-9]{8}$").WithMessage("A valid Vietnamese phone number is required.");

        RuleFor(x => x.Address)
            .MaximumLength(100).WithMessage("Address must not exceed 100 characters")
            .NotEmpty().WithMessage("Address is required");

        RuleFor(x => x.CompanyId)
            .NotEmpty().WithMessage("Company Name is required")
            .When(_ => isAdmin);

        RuleFor(x => x.RoleName)
            .Must(role => ApplicationRole.All.Contains(role)).WithMessage("A valid role is required")
            .When(_ => isAdmin);
    }
}

public class CreateUserCommandHandler(
    IUserRepository userRepository,
    IEventBus eventBus,
    ILogger<CreateUserCommandHandler> logger,
    ICompanyRepository companyRepository,
    IAuthenticationService authenticationService,
    IUserContextService userContextService)
    : IRequestHandler<CreateUserCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(CreateUserCommand request, CancellationToken cancellationToken)
    {
        var isAdmin = userContextService.IsAdminRole();
        var validator = new CreateUserValidator(isAdmin);
        var validationResult = await validator.ValidateAsync(request, cancellationToken);

        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.Select(e => e.ErrorMessage).ToList();
            return ApiResponse<bool>.Failure("Validation failed", 400, errors);
        }

        // An operator can only add managers to its own company, whatever the request says
        var companyId = isAdmin ? request.CompanyId : userContextService.GetCompanyId();
        var role = isAdmin ? request.RoleName! : ApplicationRole.MANAGER;

        if (companyId is null || (!isAdmin && !userContextService.IsOperatorRole()))
        {
            return ApiResponse<bool>.Failure(CompanyAccess.ForbiddenMessage, 403);
        }

        try
        {
            var companyName = await companyRepository.GetNameByIdAsync(companyId.Value);
            if (string.IsNullOrEmpty(companyName))
            {
                return ApiResponse<bool>.Failure("Company not found");
            }

            var newUser = new User(request.UserName, request.Email, request.Name, request.Address, request.PhoneNumber);
            var initialPassword = await userRepository.CreateUserAsync(newUser, role, companyId.Value);

            await eventBus.PublishAsync(new UserCreated(
                request.Name,
                request.Email,
                request.UserName,
                initialPassword,
                companyName,
                await authenticationService.GenerateConfirmUrl(request.Email, request.ConfirmUrl, false)
            ), cancellationToken);
            
            logger.LogInformation(
                "Published UserCreated event to queue: Name={Name}, UserName={UserName}, Email={Email}",
                request.Name,
                request.UserName,
                request.Email
            );
            return ApiResponse<bool>.SuccessResult(true);
        }
        catch (Exception ex)
        {
            return ApiResponse<bool>.FromException(ex, logger);
        }
    }
}