namespace Domain.Common;

/// <summary>Something that the request names does not exist. It is answered with 404.</summary>
public class NotFoundException(string message) : BusinessException(message);
