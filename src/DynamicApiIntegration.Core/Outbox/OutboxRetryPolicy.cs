using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>What the worker does with a delivery after an attempt.</summary>
internal enum OutboxDecision
{
    Complete,
    Skip,
    Schedule,
    DeadLetter,
}

/// <summary>Classifies attempt results and computes the durable retry schedule.</summary>
internal static class OutboxRetryPolicy
{
    /// <summary>The longest error text kept on a delivery.</summary>
    public const int MaxErrorLength = 2000;

    /// <summary>
    /// A successful attempt completes the delivery, or skips it when the mode resolved to Off. A failure is retried when
    /// its outcome is retryable and attempts remain, and dead-lettered otherwise.
    /// </summary>
    public static OutboxDecision Decide(ExecutionResult result, int attemptCount, int maxAttempts)
    {
        if (result.IsSuccess)
        {
            return result.Mode == ExecutionMode.Off ? OutboxDecision.Skip : OutboxDecision.Complete;
        }

        return IsRetryable(result) && attemptCount < maxAttempts ? OutboxDecision.Schedule : OutboxDecision.DeadLetter;
    }

    /// <summary>
    /// Timeouts, an open circuit, throttling, unexpected exceptions, and HTTP 408, 429, 5xx or no response at all
    /// (a connection failure) are retryable. Configuration, token, authentication and trigger errors, and other HTTP
    /// statuses, are not.
    /// </summary>
    public static bool IsRetryable(ExecutionResult result) => result.ErrorCategory switch
    {
        ErrorCategory.Timeout or ErrorCategory.CircuitOpen or ErrorCategory.Throttled or ErrorCategory.UnhandledException or null => true,
        ErrorCategory.HttpError => result.StatusCode is null or 408 or 429 or >= 500,
        _ => false,
    };

    /// <summary>
    /// The delay after attempt <paramref name="attemptCount"/>: <c>base × 2^(attempt − 1)</c>, capped at the maximum,
    /// then varied by ±20 % (and capped again).
    /// </summary>
    public static TimeSpan NextDelay(int attemptCount, OutboxOptions options, double jitterSample)
    {
        var exponent = Math.Clamp(attemptCount - 1, 0, 30);
        var max = options.RetryMaxDelay.TotalMilliseconds;
        var delay = Math.Min(options.RetryBaseDelay.TotalMilliseconds * Math.Pow(2, exponent), max);
        var jittered = delay * (0.8 + (0.4 * Math.Clamp(jitterSample, 0, 1)));
        return TimeSpan.FromMilliseconds(Math.Min(jittered, max));
    }

    /// <summary>Describes a failed result for <see cref="OutboxDelivery.LastError"/>.</summary>
    public static string DescribeFailure(ExecutionResult result)
    {
        var category = result.ErrorCategory?.ToString() ?? "Failure";
        var status = result.StatusCode is { } code ? $" (HTTP {code})" : string.Empty;
        return Truncate($"{category}{status}: {result.ErrorMessage}");
    }

    public static string Truncate(string text) => text.Length <= MaxErrorLength ? text : text[..MaxErrorLength];
}
