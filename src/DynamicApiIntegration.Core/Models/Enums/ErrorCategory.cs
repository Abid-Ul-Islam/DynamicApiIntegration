namespace DynamicApiIntegration.Core.Models;

/// <summary>The fixed set of reasons an execution can fail.</summary>
public enum ErrorCategory
{
    /// <summary>Configuration is missing, inactive, invalid, or not visible to the tenant.</summary>
    Configuration = 0,

    /// <summary>A token could not be resolved, formatted, or rendered within limits.</summary>
    TokenResolution = 1,

    /// <summary>Credentials could not be resolved or applied.</summary>
    Authentication = 2,

    /// <summary>A trigger condition or token mapping could not be evaluated.</summary>
    TriggerEvaluation = 3,

    /// <summary>An attempt timed out, or the overall execution budget was exhausted.</summary>
    Timeout = 4,

    /// <summary>The third party answered with a response that does not count as success.</summary>
    HttpError = 5,

    /// <summary>The endpoint's circuit breaker is open, so nothing was sent.</summary>
    CircuitOpen = 6,

    /// <summary>The endpoint's concurrency limit was reached, so nothing was sent.</summary>
    Throttled = 7,

    /// <summary>An unexpected exception occurred.</summary>
    UnhandledException = 8,
}
