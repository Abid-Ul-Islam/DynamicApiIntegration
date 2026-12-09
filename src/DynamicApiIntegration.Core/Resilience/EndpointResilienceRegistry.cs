using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Models;
using Polly;
using Polly.CircuitBreaker;

namespace DynamicApiIntegration.Core.Resilience;

/// <summary>
/// Holds the circuit breaker and concurrency limiter of each endpoint, partitioned by tenant: an open circuit for one
/// tenant's use of a shared endpoint does not block another tenant.
/// </summary>
public sealed class EndpointResilienceRegistry
{
    private readonly ConcurrentDictionary<(string Tenant, Guid EndpointId), Lazy<ResiliencePipeline<AttemptOutcome>>> _pipelines = new();
    private readonly ResilienceOptions _options;
    private readonly TimeProvider _time;

    /// <summary>Creates the registry.</summary>
    /// <param name="options">The resilience options.</param>
    /// <param name="timeProvider">The time provider.</param>
    public EndpointResilienceRegistry(ResilienceOptions options, TimeProvider? timeProvider = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Gets the pipeline for an endpoint and tenant.</summary>
    /// <param name="endpointId">The endpoint id.</param>
    /// <param name="tenantId">The executing tenant, or null.</param>
    /// <param name="endpointName">The endpoint name, used only as a metric tag for circuit state changes.</param>
    public ResiliencePipeline<AttemptOutcome> Get(Guid endpointId, string? tenantId, string? endpointName = null) =>
        _pipelines.GetOrAdd((tenantId ?? string.Empty, endpointId), _ => new Lazy<ResiliencePipeline<AttemptOutcome>>(() => Build(endpointName))).Value;

    /// <summary>Whether an attempt outcome counts as a failure for the circuit breaker: no response, 408, 429 or 5xx.</summary>
    /// <param name="outcome">The outcome.</param>
    public static bool IsBreakerFailure(AttemptOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome.StatusCode switch
        {
            null => outcome.ErrorCategory is ErrorCategory.HttpError or ErrorCategory.Timeout,
            408 or 429 => true,
            var s => s >= 500,
        };
    }

    private static ValueTask CircuitChanged(string? endpointName, string state)
    {
        var tags = Telemetry.DynamicApiTelemetry.Names(endpointName, null);
        tags.Add(Telemetry.DynamicApiTelemetry.Tags.CircuitState, state);
        Telemetry.DynamicApiTelemetry.CircuitStateChanges.Add(1, tags);
        return ValueTask.CompletedTask;
    }

    private ResiliencePipeline<AttemptOutcome> Build(string? endpointName)
    {
        var builder = new ResiliencePipelineBuilder<AttemptOutcome> { TimeProvider = _time };
        var breaker = _options.CircuitBreaker;
        if (breaker.Enabled)
        {
            builder.AddCircuitBreaker(new CircuitBreakerStrategyOptions<AttemptOutcome>
            {
                FailureRatio = breaker.FailureRatio,
                SamplingDuration = breaker.SamplingDuration,
                MinimumThroughput = breaker.MinimumThroughput,
                BreakDuration = breaker.BreakDuration,
                ShouldHandle = args => ValueTask.FromResult(args.Outcome.Result is { } result && IsBreakerFailure(result)),
                OnOpened = _ => CircuitChanged(endpointName, "Open"),
                OnHalfOpened = _ => CircuitChanged(endpointName, "HalfOpen"),
                OnClosed = _ => CircuitChanged(endpointName, "Closed"),
            });
        }

        if (_options.ConcurrencyLimit is { } limit)
        {
            builder.AddConcurrencyLimiter(new ConcurrencyLimiterOptions
            {
                PermitLimit = limit.MaxConcurrentRequests,
                QueueLimit = limit.QueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            });
        }

        return builder.Build();
    }
}
