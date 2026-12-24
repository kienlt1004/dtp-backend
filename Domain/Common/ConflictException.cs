namespace Domain.Common;

/// <summary>
/// The request is fine, but the current state of the data does not allow it, for example because an order is already paid.
/// It is answered with 409.
/// </summary>
public class ConflictException(string message) : BusinessException(message);
