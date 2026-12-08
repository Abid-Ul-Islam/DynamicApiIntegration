using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Exceptions;

/// <summary>An attempt timed out, or the overall execution budget ran out.</summary>
public class ApiExecutionTimeoutException : DynamicApiException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The inner exception, if any.</param>
    public ApiExecutionTimeoutException(string message, Exception? innerException = null)
        : base(ErrorCategory.Timeout, message, innerException)
    {
    }
}
