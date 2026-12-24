using Domain.Common;

namespace Application.Common;

public static class ExceptionExtensions
{
    public const string GenericMessage = "An unexpected error occurred. Please try again later.";

    /// <summary>
    /// The domain reports broken rules with an AggregateException that has only a message.
    /// One that wraps other exceptions comes from the runtime, so its text is internal.
    /// </summary>
    public static bool IsBusinessError(this Exception exception) =>
        exception is BusinessException or AggregateException { InnerExceptions.Count: 0 };
}
