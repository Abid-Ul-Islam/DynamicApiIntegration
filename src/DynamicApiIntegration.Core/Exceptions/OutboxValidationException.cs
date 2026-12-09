using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Exceptions;

/// <summary>An event was rejected at enqueue; nothing was written to the outbox.</summary>
public class OutboxValidationException : DynamicApiException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">Why the event was rejected.</param>
    /// <param name="category">The error category; <see cref="ErrorCategory.TriggerEvaluation"/> for a bad event, <see cref="ErrorCategory.Configuration"/> for a bad tenant.</param>
    /// <param name="innerException">The inner exception, if any.</param>
    public OutboxValidationException(string message, ErrorCategory category = ErrorCategory.TriggerEvaluation, Exception? innerException = null)
        : base(category, message, innerException)
    {
    }
}
