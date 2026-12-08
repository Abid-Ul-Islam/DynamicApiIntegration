using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Exceptions;

/// <summary>Base type for exceptions raised by the library.</summary>
public class DynamicApiException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="category">The error category.</param>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The inner exception, if any.</param>
    public DynamicApiException(ErrorCategory category, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Category = category;
    }

    /// <summary>The error category the exception maps to.</summary>
    public ErrorCategory Category { get; }
}
