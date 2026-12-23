using Application.Common;
using Application.Contracts;
using Application.Contracts.Authentication;
using Application.Contracts.Cloudinary;
using Application.Contracts.Persistence;
using Domain.Entities;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Application.Features.Wallet.Commands;

public record OtpUserConfig(string? CurrentOtp) : IRequest<ApiResponse<string>>;

public class OtpUserConfigHandler(
    UserManager<User> manager,
    IAuthenticatorService service,
    IOtpService otpService,
    IDtpDbContext context,
    IUserContextService userService,
    ICloudinaryService cloudinaryService,
    ILogger<OtpUserConfigHandler> logger
) : IRequestHandler<OtpUserConfig, ApiResponse<string>>
{
    private static readonly TimeSpan ImageDeletionTimeout = TimeSpan.FromSeconds(10);

    public async Task<ApiResponse<string>> Handle(OtpUserConfig request, CancellationToken cancellationToken)
    {
        var userId = userService.GetCurrentUserId()!;
        var user = await manager.FindByIdAsync(userId);

        if (user is null)
        {
            return ApiResponse<string>.Failure("User not found.", 401);
        }

        var isExposed = await otpService.IsKeyExposedAsync(userId);

        // An exposed key proves nothing, so it is replaced without asking for its code
        if (user.OtpKey is not null && !isExposed)
        {
            if (string.IsNullOrEmpty(request.CurrentOtp))
            {
                return ApiResponse<string>.Failure("OTP is already configured. Send the current OTP to replace it.");
            }

            var status = await otpService.VerifyAsync(user, request.CurrentOtp);
            if (status == OtpStatus.TooManyAttempts)
            {
                return ApiResponse<string>.Failure("Too many OTP attempts. Please try again later.", 429);
            }

            if (status != OtpStatus.Valid)
            {
                return ApiResponse<string>.Failure("Invalid OTP.");
            }
        }

        var key = service.GenerateSecretKey();
        user.OtpKey = key;
        var result = await manager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            return ApiResponse<string>.Failure("OTP could not be configured. Please try again.");
        }

        if (isExposed) await RemoveExposedQrAsync(userId, cancellationToken);

        var qrByte = service.GenerateQrCode(key, user.Email!);
        return ApiResponse<string>.SuccessResult($"data:image/png;base64,{Convert.ToBase64String(qrByte)}");
    }

    private async Task RemoveExposedQrAsync(string userId, CancellationToken cancellationToken)
    {
        var refId = Guid.Parse(userId);
        var urls = await context.ImageUrls.Where(x => x.RefId == refId).ToListAsync(cancellationToken);
        context.ImageUrls.RemoveRange(urls);
        await context.SaveChangesAsync(cancellationToken);

        try
        {
            await cloudinaryService.DeleteImageAsync($"Otp/{userId}").WaitAsync(ImageDeletionTimeout, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The old OTP image of user {UserId} could not be deleted", userId);
        }
    }
}