namespace DynamicApiIntegration.Core.Models;

/// <summary>The outcome of one execution. Failures other than caller cancellation are returned, never thrown.</summary>
public sealed class ExecutionResult
{
    /// <summary>Whether the execution succeeded.</summary>
    public bool IsSuccess { get; init; }

    /// <summary>The effective execution mode.</summary>
    public ExecutionMode Mode { get; init; }

    /// <summary>The final response status code, when a response was received.</summary>
    public int? StatusCode { get; init; }

    /// <summary>Sanitized response headers.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ResponseHeaders { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The response body, bounded by the response size cap.</summary>
    public string? ResponseBody { get; init; }

    /// <summary>True when the response body was cut at the size cap.</summary>
    public bool IsResponseTruncated { get; init; }

    /// <summary>The number of HTTP attempts made.</summary>
    public int AttemptCount { get; init; }

    /// <summary>Total elapsed time.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>The failure category, when the execution failed.</summary>
    public ErrorCategory? ErrorCategory { get; init; }

    /// <summary>The failure message, when the execution failed.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>The correlation id used.</summary>
    public string CorrelationId { get; init; } = string.Empty;

    /// <summary>The id of the execution log record, when one was written.</summary>
    public Guid? ExecutionLogId { get; init; }
}
