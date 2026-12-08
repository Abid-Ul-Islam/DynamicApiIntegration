using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Exceptions;

/// <summary>Tokens could not be resolved, formatted, or rendered within limits.</summary>
public class TokenResolutionException : DynamicApiException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="unresolvedTokens">Names of the tokens that could not be resolved, if any.</param>
    /// <param name="innerException">The inner exception, if any.</param>
    public TokenResolutionException(string message, IReadOnlyList<string>? unresolvedTokens = null, Exception? innerException = null)
        : base(ErrorCategory.TokenResolution, message, innerException)
    {
        UnresolvedTokens = unresolvedTokens ?? [];
    }

    /// <summary>Names of the tokens that could not be resolved.</summary>
    public IReadOnlyList<string> UnresolvedTokens { get; }
}
