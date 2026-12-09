using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;
using Polly.CircuitBreaker;
using Polly.RateLimiting;

namespace DynamicApiIntegration.Core.Resilience;

/// <summary>A summary of one attempt.</summary>
/// <param name="Number">The attempt number, starting at 1.</param>
/// <param name="StatusCode">The status code, or null.</param>
/// <param name="ErrorCategory">The failure category when no response was received, or null.</param>
/// <param name="ExceptionType">The exception type name when no response was received, or null.</param>
/// <param name="Duration">The attempt duration.</param>
/// <param name="DelayBefore">The delay waited before this attempt.</param>
public sealed record AttemptSummary(int Number, int? StatusCode, ErrorCategory? ErrorCategory, string? ExceptionType, TimeSpan Duration, TimeSpan DelayBefore);

/// <summary>The result of an execution's attempts.</summary>
public sealed class ResilientOutcome
{
    /// <summary>Whether the last response counts as a success.</summary>
    public bool IsSuccess { get; init; }

    /// <summary>The last attempt's outcome, or null when no attempt was made (circuit open, throttled).</summary>
    public AttemptOutcome? LastAttempt { get; init; }

    /// <summary>The number of attempts sent.</summary>
    public int AttemptCount => Attempts.Count;

    /// <summary>Every attempt, in order.</summary>
    public IReadOnlyList<AttemptSummary> Attempts { get; init; } = [];

    /// <summary>The failure category, or null on success.</summary>
    public ErrorCategory? ErrorCategory { get; init; }

    /// <summary>The failure message, or null on success.</summary>
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// Runs the attempts of one execution: retries on the configured conditions with backoff, jitter and capped
/// <c>Retry-After</c>, within an overall budget, each attempt through the endpoint's circuit breaker and concurrency
/// limiter. The same <see cref="OutboundRequest"/> is rebuilt for every attempt, so headers (including the idempotency
/// key) and body are identical.
/// </summary>
public sealed class ResilientRequestExecutor
{
    private readonly HttpAttemptSender _sender;
    private readonly EndpointResilienceRegistry _registry;
    private readonly ResilienceOptions _options;
    private readonly TimeProvider _time;

    /// <summary>Creates the executor.</summary>
    /// <param name="sender">Sends single attempts.</param>
    /// <param name="registry">The circuit breakers and limiters.</param>
    /// <param name="options">The resilience options.</param>
    /// <param name="timeProvider">The time provider.</param>
    public ResilientRequestExecutor(HttpAttemptSender sender, EndpointResilienceRegistry registry, ResilienceOptions options, TimeProvider? timeProvider = null)
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Waits between attempts. Replaceable in tests.</summary>
    internal Func<TimeSpan, CancellationToken, Task>? Delay { get; set; }

    /// <summary>Returns a value in [0, 1) for jitter. Replaceable in tests.</summary>
    internal Func<double> NextRandom { get; set; } = Random.Shared.NextDouble;

    /// <summary>Runs the attempts.</summary>
    /// <param name="client">The endpoint's HTTP client.</param>
    /// <param name="request">The rendered request.</param>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="subscription">The subscription.</param>
    /// <param name="tenantId">The executing tenant, for circuit and limiter partitioning.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <exception cref="OperationCanceledException">The caller cancelled; no further attempts are made.</exception>
    public async Task<ResilientOutcome> ExecuteAsync(
        HttpClient client,
        OutboundRequest request,
        ApiEndpoint endpoint,
        ApiSubscription subscription,
        string? tenantId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(subscription);
        var delay = Delay ?? ((d, ct) => Task.Delay(d, _time, ct));
        var attemptTimeout = TimeSpan.FromSeconds(Math.Max(1, subscription.TimeoutSeconds ?? endpoint.DefaultTimeoutSeconds));
        var maxRetries = Math.Max(0, subscription.GetEffectiveMaxRetryCount());
        var budget = _options.ExecutionBudget ?? Min(attemptTimeout * (maxRetries + 1), _options.MaxExecutionBudget);
        var pipeline = _registry.Get(endpoint.Id, tenantId, endpoint.Name);
        var started = _time.GetTimestamp();
        var attempts = new List<AttemptSummary>();
        var delayBefore = TimeSpan.Zero;
        AttemptOutcome? previous = null;

        for (var number = 1; ; number++)
        {
            var remaining = budget - _time.GetElapsedTime(started);
            if (previous is not null && remaining <= TimeSpan.Zero)
            {
                // The wait before this retry ran past the budget (timers can fire late).
                return Stop(attempts, previous, Models.ErrorCategory.Timeout, $"The execution budget ({budget.TotalSeconds:0.###} s) ran out before the next attempt.");
            }

            var timeout = Min(attemptTimeout, remaining);
            var attemptStarted = _time.GetTimestamp();
            AttemptOutcome outcome;
            using var activity = Telemetry.DynamicApiTelemetry.Source.StartActivity("dynamic_api.attempt");
            activity?.SetTag(Telemetry.DynamicApiTelemetry.Tags.Endpoint, endpoint.Name);
            activity?.SetTag(Telemetry.DynamicApiTelemetry.Tags.Subscription, subscription.Name);
            activity?.SetTag(Telemetry.DynamicApiTelemetry.Tags.Attempt, number);
            try
            {
                outcome = await pipeline.ExecuteAsync(
                    static async (state, token) => await state.Sender.SendAsync(state.Client, state.Request, state.Timeout, token).ConfigureAwait(false),
                    (Sender: _sender, Client: client, Request: request, Timeout: timeout),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (BrokenCircuitException ex)
            {
                Telemetry.DynamicApiTelemetry.SetError(activity, Models.ErrorCategory.CircuitOpen);
                return Stop(attempts, null, Models.ErrorCategory.CircuitOpen, "The circuit for this endpoint is open; the request was not sent. " + ex.Message);
            }
            catch (RateLimiterRejectedException)
            {
                Telemetry.DynamicApiTelemetry.SetError(activity, Models.ErrorCategory.Throttled);
                return Stop(attempts, null, Models.ErrorCategory.Throttled, "The endpoint's concurrency limit was reached; the request was not sent.");
            }

            attempts.Add(new AttemptSummary(number, outcome.StatusCode, outcome.ErrorCategory, outcome.Exception?.GetType().Name, _time.GetElapsedTime(attemptStarted), delayBefore));

            var evaluation = outcome.StatusCode is { } status ? SuccessEvaluator.Evaluate(subscription, status, outcome.Body) : null;
            var succeeded = evaluation?.IsSuccess == true;
            var category = outcome.ErrorCategory ?? Models.ErrorCategory.HttpError;
            RecordAttempt(activity, endpoint, subscription, outcome.StatusCode, succeeded ? null : category);
            if (succeeded)
            {
                return new ResilientOutcome { IsSuccess = true, LastAttempt = outcome, Attempts = attempts };
            }

            previous = outcome;
            var message = outcome.ErrorMessage ?? evaluation?.FailureReason;
            if (number > maxRetries || !RetryPolicy.IsRetryable(subscription, outcome, _options.DefaultRetryStatusCodes))
            {
                return Stop(attempts, outcome, category, message);
            }

            var retryAfter = RetryPolicy.RetryAfter(outcome, _time.GetUtcNow());
            if (retryAfter > _options.RetryAfterCap)
            {
                return Stop(attempts, outcome, category, $"{message} Retry-After ({retryAfter.Value.TotalSeconds:0} s) exceeds the cap; not retrying.");
            }

            delayBefore = retryAfter ?? RetryPolicy.BackoffDelay(subscription, number, NextRandom());
            if (_time.GetElapsedTime(started) + delayBefore >= budget)
            {
                return Stop(attempts, outcome, Models.ErrorCategory.Timeout, $"{message} The execution budget ({budget.TotalSeconds:0.###} s) does not allow another attempt.");
            }

            Telemetry.DynamicApiTelemetry.Retries.Add(1, Telemetry.DynamicApiTelemetry.Names(endpoint.Name, subscription.Name));
            activity?.Dispose();
            await delay(delayBefore, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void RecordAttempt(System.Diagnostics.Activity? activity, ApiEndpoint endpoint, ApiSubscription subscription, int? statusCode, ErrorCategory? category)
    {
        activity?.SetTag(Telemetry.DynamicApiTelemetry.Tags.StatusCode, statusCode);
        Telemetry.DynamicApiTelemetry.SetError(activity, category);
        var tags = Telemetry.DynamicApiTelemetry.Names(endpoint.Name, subscription.Name);
        Telemetry.DynamicApiTelemetry.AddIfSet(ref tags, Telemetry.DynamicApiTelemetry.Tags.StatusClass, Telemetry.DynamicApiTelemetry.StatusClass(statusCode));
        Telemetry.DynamicApiTelemetry.AddIfSet(ref tags, Telemetry.DynamicApiTelemetry.Tags.ErrorType, category?.ToString());
        Telemetry.DynamicApiTelemetry.Attempts.Add(1, tags);
    }

    private static ResilientOutcome Stop(List<AttemptSummary> attempts, AttemptOutcome? last, ErrorCategory category, string? message) =>
        new() { IsSuccess = false, LastAttempt = last, Attempts = attempts, ErrorCategory = category, ErrorMessage = message?.Trim() };

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
}
