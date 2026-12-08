using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Exceptions;

/// <summary>Credentials could not be resolved or applied. Messages name secret references, never secret values.</summary>
public class ApiAuthenticationException : DynamicApiException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message (must not contain credential values).</param>
    /// <param name="innerException">The inner exception, if any.</param>
    public ApiAuthenticationException(string message, Exception? innerException = null)
        : base(ErrorCategory.Authentication, message, innerException)
    {
    }
}
