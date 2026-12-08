namespace DynamicApiIntegration.Core.Models;

/// <summary>One record per <see cref="ExecutionMode.Live"/> or <see cref="ExecutionMode.Shadow"/> execution. All text fields are sanitized and bounded.</summary>
public sealed class ApiExecutionLog
{
    /// <summary>Primary key (UUIDv7 recommended for index locality).</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant the execution ran for, or null.</summary>
    public string? TenantId { get; set; }

    /// <summary>The endpoint id, when it was resolved.</summary>
    public Guid? EndpointId { get; set; }

    /// <summary>The subscription id, when it was resolved.</summary>
    public Guid? SubscriptionId { get; set; }

    /// <summary>The trigger that started the execution, if any.</summary>
    public Guid? TriggerId { get; set; }

    /// <summary>The event that fired the trigger, if any.</summary>
    public string? TriggerEventName { get; set; }

    /// <summary>Endpoint name snapshot.</summary>
    public string? EndpointName { get; set; }

    /// <summary>Subscription name snapshot.</summary>
    public string? SubscriptionName { get; set; }

    /// <summary>The effective mode.</summary>
    public ExecutionMode ExecutionMode { get; set; }

    /// <summary>The correlation id.</summary>
    public string CorrelationId { get; set; } = string.Empty;

    /// <summary>The trace id of the execution span.</summary>
    public string? TraceId { get; set; }

    /// <summary>The span id of the execution span.</summary>
    public string? SpanId { get; set; }

    /// <summary>The HTTP method.</summary>
    public string HttpMethod { get; set; } = string.Empty;

    /// <summary>The resolved URL, with sensitive values redacted.</summary>
    public string? ResolvedUrl { get; set; }

    /// <summary>The request headers as JSON, with sensitive values redacted.</summary>
    public string? RequestHeadersJson { get; set; }

    /// <summary>The request body, redacted and truncated.</summary>
    public string? RequestBody { get; set; }

    /// <summary>The final response status code; null in Shadow mode or when no response arrived.</summary>
    public int? ResponseStatusCode { get; set; }

    /// <summary>The response headers as JSON, with sensitive values redacted.</summary>
    public string? ResponseHeadersJson { get; set; }

    /// <summary>The response body, redacted and truncated.</summary>
    public string? ResponseBody { get; set; }

    /// <summary>Total HTTP attempts; 0 in Shadow mode.</summary>
    public int AttemptCount { get; set; }

    /// <summary>JSON summary of each attempt (number, status or exception type, duration, delay before the next).</summary>
    public string? AttemptsJson { get; set; }

    /// <summary>Total elapsed milliseconds.</summary>
    public long DurationMs { get; set; }

    /// <summary>Whether the execution succeeded.</summary>
    public bool IsSuccess { get; set; }

    /// <summary>The failure category, when it failed.</summary>
    public ErrorCategory? ErrorCategory { get; set; }

    /// <summary>The failure message, redacted.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>JSON record of outcome hook failures, if any.</summary>
    public string? OutcomeHookErrorsJson { get; set; }

    /// <summary>Marks the configuration version that produced this execution.</summary>
    public string? ConfigurationVersion { get; set; }

    /// <summary>When the execution started, in UTC.</summary>
    public DateTimeOffset ExecutedAtUtc { get; set; }
}
