namespace Application.Contracts.Authentication;

public record PendingEmailChange(string UserId, string NewEmail);

/// <summary>Keeps an email change that the owner of the new address has not confirmed yet.</summary>
public interface IEmailChangeService
{
    /// <summary>Stores the change, replacing an earlier one of the same user, and returns the confirmation token.</summary>
    Task<string> CreateAsync(string userId, string newEmail);

    /// <summary>Returns the change and removes it, so that a token works once. Null when unknown or expired.</summary>
    Task<PendingEmailChange?> TakeAsync(string token);
}
