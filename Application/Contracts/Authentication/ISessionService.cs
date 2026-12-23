namespace Application.Contracts.Authentication;

public interface ISessionService
{
    /// <summary>
    /// Ends every session of the user: issued access tokens stop working, and the refresh token and any
    /// pending email change are dropped.
    /// </summary>
    Task RevokeAllAsync(string userId);
}
