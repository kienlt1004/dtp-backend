using Application.Contracts;
using Application.Contracts.Authentication;
using Domain.Constants;
using Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Api.Filters;

public class OtpAuthorizeFilter(
    UserManager<User> userManager,
    IUserContextService userService,
    IOtpService otpService
) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!IsRequired(context))
        {
            await next();
            return;
        }

        context.Result = await CheckAsync(context.HttpContext.Request.Headers[ApplicationConst.XOtp].FirstOrDefault());

        if (context.Result is null) await next();
    }

    protected virtual bool IsRequired(ActionExecutingContext context) => true;

    /// <summary>Returns null when the OTP is accepted.</summary>
    private async Task<IActionResult?> CheckAsync(string? otpHeader)
    {
        if (string.IsNullOrEmpty(otpHeader)) return new BadRequestObjectResult("OTP is required.");

        var userId = userService.GetCurrentUserId();
        var user = userId is null ? null : await userManager.FindByIdAsync(userId);

        if (user is null) return new UnauthorizedObjectResult("User not found.");

        if (user.OtpKey is null) return new BadRequestObjectResult("OTP is not configured.");

        if (await otpService.IsKeyExposedAsync(user.Id))
        {
            return new BadRequestObjectResult("Your OTP setup is no longer safe. Please set up OTP again.");
        }

        return await otpService.VerifyAsync(user, otpHeader) switch
        {
            OtpStatus.Valid => null,
            OtpStatus.TooManyAttempts => new ObjectResult("Too many OTP attempts. Please try again later.")
                { StatusCode = StatusCodes.Status429TooManyRequests },
            _ => new BadRequestObjectResult("Invalid OTP.")
        };
    }
}