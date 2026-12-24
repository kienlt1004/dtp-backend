using Domain.Entities;

namespace Application.Contracts.Authentication;

public enum OtpStatus
{
    Valid,
    Invalid,
    TooManyAttempts
}

public interface IOtpService
{
    /// <summary>Checks the code. A code is accepted once, and failed attempts are limited per user.</summary>
    Task<OtpStatus> VerifyAsync(User user, string code);

    /// <summary>
    /// True when the key was published: older versions uploaded its QR code to a public URL and saved that URL.
    /// </summary>
    Task<bool> IsKeyExposedAsync(string userId);
}
