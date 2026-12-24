namespace Domain.Common;

/// <summary>A rejected operation whose message is written for the client and is safe to return.</summary>
public class BusinessException(string message) : Exception(message);
