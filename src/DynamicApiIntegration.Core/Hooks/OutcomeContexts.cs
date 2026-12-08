using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Hooks;

/// <summary>What outcome handlers receive. Sensitive token values and secrets are redacted.</summary>
public abstract class ApiOutcomeContext
{
    /// <summary>The endpoint.</summary>
    public required ApiEndpoint Endpoint { get; init; }

    /// <summary>The subscription.</summary>
    public required ApiSubscription Subscription { get; init; }

    /// <summary>The tenant the execution ran for, or null.</summary>
    public string? TenantId { get; init; }

    /// <summary>The trigger that started the execution, or null.</summary>
    public Guid? TriggerId { get; init; }

    /// <summary>The event that started the execution, or null.</summary>
    public string? EventName { get; init; }

    /// <summary>The correlation id.</summary>
    public required string CorrelationId { get; init; }

    /// <summary>The effective mode.</summary>
    public ExecutionMode Mode { get; init; }

    /// <summary>The response status code, or null when there was no response (Shadow, or no response received).</summary>
    public int? StatusCode { get; init; }

    /// <summary>The response headers, with sensitive values redacted.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ResponseHeaders { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The (bounded) response body, or null.</summary>
    public string? ResponseBody { get; init; }

    /// <summary>The resolved tokens; sensitive values are replaced by the redaction marker.</summary>
    public IReadOnlyDictionary<string, object?> Tokens { get; init; } = new Dictionary<string, object?>();

    /// <summary>The execution duration so far.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>
    /// The id of the execution log record. The record is written after the handlers finish (so it can include their
    /// errors), and is missing if the log store fails.
    /// </summary>
    public Guid? ExecutionLogId { get; init; }
}

/// <summary>The context of a successful execution.</summary>
public sealed class ApiSuccessContext : ApiOutcomeContext;

/// <summary>The context of a failed execution.</summary>
public sealed class ApiFailureContext : ApiOutcomeContext
{
    /// <summary>The failure category.</summary>
    public required ErrorCategory ErrorCategory { get; init; }

    /// <summary>The failure message, with secrets redacted.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>The exception behind the failure, if there was one. Its own message is not redacted.</summary>
    public Exception? Exception { get; init; }

    /// <summary>The number of attempts sent.</summary>
    public int AttemptCount { get; init; }

    /// <summary>Whether the failure is likely temporary (timeouts, open circuit, throttling, 408, 429, 5xx, network errors).</summary>
    public bool IsTransient { get; init; }
}
