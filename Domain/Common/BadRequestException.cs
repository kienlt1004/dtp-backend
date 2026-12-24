namespace Domain.Common;

/// <summary>A business error that the client can fix by sending another request. It is answered with 400.</summary>
public class BadRequestException(string message) : BusinessException(message);
