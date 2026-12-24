namespace Domain.Common;

/// <summary>The user is known but may not do this. It is answered with 403.</summary>
public class ForbiddenException(string message) : BusinessException(message);
