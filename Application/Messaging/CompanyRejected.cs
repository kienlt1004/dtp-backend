namespace Application.Messaging;

/// <summary>
/// The link leads to the form with which the company sends its data again. It is secret and works once, until the time in
/// ExpiresAt.
/// </summary>
public record CompanyRejected(
    string CompanyName,
    string Email,
    string Reason,
    string ConfirmUrl,
    DateTime ExpiresAt);
