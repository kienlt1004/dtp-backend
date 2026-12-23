using Application.Common;
using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Contracts.EventBus;
using Application.Contracts.Persistence;
using Application.Messaging;
using Domain.Constants;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application.Features.Users.Commands;

public record UpdateProfileCommand(
    string Id,
    string UserName,
    string Name,
    string Email,
    string PhoneNumber,
    string Address,
    string? RoleName,
    string? ConfirmUrl = null
) : IConfirmUrlRequest
{
    // Only needed when the email changes, so clients may leave it empty
    string? IConfirmUrlRequest.ConfirmUrl => string.IsNullOrWhiteSpace(ConfirmUrl) ? null : ConfirmUrl;
}

public class UpdateProfileValidator : AbstractValidator<UpdateProfileCommand>
{
    public UpdateProfileValidator()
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
    }
}

public class UpdateProfileCommandHandler(
    IUserRepository userRepository,
    IUserContextService userContextService,
    ISessionService sessionService,
    IEmailChangeService emailChangeService,
    IEventBus eventBus,
    ILogger<UpdateProfileCommandHandler> logger)
    : IRequestHandler<UpdateProfileCommand, ApiResponse<bool>>
{
    public async Task<ApiResponse<bool>> Handle(UpdateProfileCommand request, CancellationToken cancellationToken)
    {
        var isAdmin = userContextService.IsAdminRole();
        if (!isAdmin && userContextService.GetCurrentUserId() != request.Id)
        {
            return ApiResponse<bool>.Failure(CompanyAccess.ForbiddenMessage, 403);
        }

        var validator = new UpdateProfileValidator();
        var validationResult = await validator.ValidateAsync(request, cancellationToken);

        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.Select(e => e.ErrorMessage).ToList();
            return ApiResponse<bool>.Failure("Validation failed", 400, errors);
        }

        try
        {
            var user = await userRepository.GetUserDetailAsync(request.Id, false);
            if (user is null) return ApiResponse<bool>.Failure("User not found", 404);

            var newRole = string.IsNullOrWhiteSpace(request.RoleName) ? null : request.RoleName;
            if (newRole == await userRepository.GetUserRole(user.Id)) newRole = null;

            if (newRole is not null)
            {
                if (!isAdmin) return ApiResponse<bool>.Failure("Only an admin can change roles", 403);

                if (!ApplicationRole.All.Contains(newRole)) return ApiResponse<bool>.Failure("Role is not valid");

                if (await userRepository.IsLastActiveAdminAsync(user.Id))
                    return ApiResponse<bool>.Failure("The last active admin cannot change to another role");
            }

            var emailChanged = !string.Equals(user.Email, request.Email, StringComparison.OrdinalIgnoreCase);
            if (emailChanged)
            {
                if (string.IsNullOrWhiteSpace(request.ConfirmUrl))
                    return ApiResponse<bool>.Failure("ConfirmUrl is required to change the email");

                if (await userRepository.IsEmailTakenAsync(request.Email, user.Id))
                    return ApiResponse<bool>.Failure($"Email '{request.Email}' is already taken.");
            }

            // The current email stays in use until the owner of the new one confirms it
            user.UpdateProfile(request.Name, request.Address, request.PhoneNumber,
                emailChanged ? user.Email! : request.Email, request.UserName);

            var result = await userRepository.UpdateProfileAsync(user, newRole);
            if (!result) return ApiResponse<bool>.Failure("Profile update failed");

            // Before the email change is stored, because this also drops pending changes
            if (newRole is not null) await sessionService.RevokeAllAsync(user.Id);

            if (!emailChanged) return ApiResponse<bool>.SuccessResult(true);

            var token = await emailChangeService.CreateAsync(user.Id, request.Email);
            await eventBus.PublishAsync(
                new EmailConfirmed(user.Name, request.Email, ConfirmationToken.AppendTo(request.ConfirmUrl!, token)),
                cancellationToken);

            return ApiResponse<bool>.SuccessResult(true, "Check the new email address to confirm the change");
        }
        catch (Exception ex)
        {
            return ApiResponse<bool>.FromException(ex, logger);
        }
    }
}