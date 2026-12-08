using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Validation;

namespace DynamicApiIntegration.Core.Exceptions;

/// <summary>Configuration is missing, invalid, or would violate a uniqueness rule.</summary>
public class EndpointConfigurationException : DynamicApiException
{
    /// <summary>Creates the exception from validation issues.</summary>
    /// <param name="issues">The validation errors.</param>
    public EndpointConfigurationException(IReadOnlyList<ConfigurationValidationIssue> issues)
        : base(ErrorCategory.Configuration, BuildMessage(issues))
    {
        Issues = issues;
    }

    /// <summary>Creates the exception from a message.</summary>
    /// <param name="message">The message.</param>
    public EndpointConfigurationException(string message)
        : base(ErrorCategory.Configuration, message)
    {
        Issues = [];
    }

    /// <summary>The validation issues, when the exception was raised by validation.</summary>
    public IReadOnlyList<ConfigurationValidationIssue> Issues { get; }

    private static string BuildMessage(IReadOnlyList<ConfigurationValidationIssue> issues) =>
        issues.Count == 0
            ? "Configuration is invalid."
            : "Configuration is invalid: " + string.Join("; ", issues.Select(i => i.ToString()));
}
