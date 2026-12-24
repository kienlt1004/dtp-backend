using Application.Common;
using Application.Contracts.Authentication;
using Application.Dtos;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace Application.Features.Users.Commands;

public record LoginCommand(string UserName, string Password, string FcmToken = "")
    : IRequest<ApiResponse<AccessTokenResponse>>;

public class LoginValidator : AbstractValidator<LoginCommand>
{
    public LoginValidator()
    {
        RuleFor(x => x.UserName).NotEmpty().WithMessage("UserName is required");
        RuleFor(x => x.Password).NotEmpty().WithMessage("Password is required");
    }
}

public class LoginHandler(IAuthenticationService authenticationService, ILogger<LoginHandler> logger)
    : IRequestHandler<LoginCommand, ApiResponse<AccessTokenResponse>>
{
    public async Task<ApiResponse<AccessTokenResponse>> Handle(LoginCommand request,
        CancellationToken cancellationToken)
    {
        try
        {
            var user = new LoginRequestDto(request.UserName, request.Password);
            var tokenResponse = await authenticationService.LoginAsync(user);

            return ApiResponse<AccessTokenResponse>.SuccessResult(tokenResponse);
        }
        catch (Exception ex)
        {
            return ApiResponse<AccessTokenResponse>.FromException(ex, logger);
        }
    }
}