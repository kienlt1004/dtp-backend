using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Features.Payment.Commands;
using Domain.Entities;
using Domain.Enum;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Api.Filters;

/// <summary>
/// The check of <see cref="OtpAuthorizeFilter"/> for every payment that is not made at PayOS. It looks at the same
/// object that the handler gets, so there is no way to ask for one method and be checked for another.
/// </summary>
public class PaymentOtpFilter(
    UserManager<User> userManager,
    IUserContextService userService,
    IOtpService otpService
) : OtpAuthorizeFilter(userManager, userService, otpService)
{
    protected override bool IsRequired(ActionExecutingContext context) =>
        !context.ActionArguments.Values.OfType<PaymentProcessor>().Any(x => x.Method is null or PaymentMethod.PayOs);
}
