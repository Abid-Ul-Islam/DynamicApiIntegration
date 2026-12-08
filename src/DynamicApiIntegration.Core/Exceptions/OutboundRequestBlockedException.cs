using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Exceptions;

/// <summary>A connection was refused because the host resolved only to blocked addresses (category <see cref="ErrorCategory.Configuration"/>).</summary>
public class OutboundRequestBlockedException : DynamicApiException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    public OutboundRequestBlockedException(string message)
        : base(ErrorCategory.Configuration, message)
    {
    }
}
