using System.Net.Http.Headers;
using DynamicApiIntegration.Core.Exceptions;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Validation;

namespace DynamicApiIntegration.Core.Resilience;

/// <summary>Retry rules: which outcomes are retried, and how long to wait.</summary>
public static class RetryPolicy
{
    /// <summary>Returns whether a failed attempt may be retried.</summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="outcome">The attempt outcome.</param>
    /// <param name="defaultStatusCodes">The default retry status codes.</param>
    /// <exception cref="EndpointConfigurationException">The stored retry status codes are invalid.</exception>
    public static bool IsRetryable(ApiSubscription subscription, AttemptOutcome outcome, IReadOnlyList<int> defaultStatusCodes)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(outcome);
        if (outcome.StatusCode is { } status)
        {
            return RetryStatusCodes(subscription, defaultStatusCodes).Contains(status);
        }

        return outcome.ErrorCategory switch
        {
            ErrorCategory.HttpError => subscription.RetryOnHttpRequestException,
            ErrorCategory.Timeout => subscription.RetryOnTimeout,
            _ => false,
        };
    }

    /// <summary>The backoff delay before retry number <paramref name="retry"/> (1 for the second attempt).</summary>
    /// <param name="subscription">The subscription (base delay, strategy, jitter).</param>
    /// <param name="retry">The retry number, starting at 1.</param>
    /// <param name="random">A value in [0, 1) used for jitter.</param>
    public static TimeSpan BackoffDelay(ApiSubscription subscription, int retry, double random)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentOutOfRangeException.ThrowIfLessThan(retry, 1);
        double baseMs = Math.Max(0, subscription.RetryDelayMilliseconds);
        var ms = subscription.BackoffStrategy switch
        {
            BackoffStrategy.Constant => baseMs,
            BackoffStrategy.Linear => baseMs * retry,
            _ => baseMs * Math.Pow(2, Math.Min(retry - 1, 30)),
        };

        if (subscription.UseJitter)
        {
            ms *= 0.75 + (0.5 * random);
        }

        return TimeSpan.FromMilliseconds(Math.Min(ms, TimeSpan.FromHours(1).TotalMilliseconds));
    }

    /// <summary>The <c>Retry-After</c> delay of a 429 or 503 response, or null.</summary>
    /// <param name="outcome">The attempt outcome.</param>
    /// <param name="now">The current time, for HTTP-date values.</param>
    public static TimeSpan? RetryAfter(AttemptOutcome outcome, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (outcome.StatusCode is not (429 or 503) || outcome.RetryAfter is not RetryConditionHeaderValue header)
        {
            return null;
        }

        var delay = header.Delta ?? (header.Date is { } date ? date - now : null);
        return delay is { } d && d < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }

    private static IReadOnlyList<int> RetryStatusCodes(ApiSubscription subscription, IReadOnlyList<int> defaults)
    {
        if (string.IsNullOrWhiteSpace(subscription.RetryOnStatusCodes))
        {
            return defaults;
        }

        return StatusCodeList.TryParse(subscription.RetryOnStatusCodes, out var codes, out var invalid)
            ? codes
            : throw new EndpointConfigurationException($"The retry status code '{invalid}' is invalid.");
    }
}
