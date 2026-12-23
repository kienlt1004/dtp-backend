namespace Application.Contracts.Firebase;

/// <summary>Sending never throws: a notification must not break the operation that triggered it.</summary>
public interface IFcmService
{
    Task SendToUserAsync(string userId, string title, string body);
    Task SendToRoleAsync(string role, string title, string body);
}