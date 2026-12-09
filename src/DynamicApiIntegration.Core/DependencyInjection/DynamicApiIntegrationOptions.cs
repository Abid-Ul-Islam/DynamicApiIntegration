using DynamicApiIntegration.Core.Auth;
using DynamicApiIntegration.Core.Caching;
using DynamicApiIntegration.Core.Conditions;
using DynamicApiIntegration.Core.Execution;
using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Logging;
using DynamicApiIntegration.Core.Resilience;
using DynamicApiIntegration.Core.Triggers;

namespace DynamicApiIntegration.Core.DependencyInjection;

/// <summary>All library settings. Defaults are the secure ones; see the README for how to relax them.</summary>
public sealed class DynamicApiIntegrationOptions
{
    /// <summary>Execution modes, runtime overrides, rendering and configuration validation.</summary>
    public ExecutionOptions Execution { get; } = new();

    /// <summary>HTTPS, host allow-list, internal address ranges and response size.</summary>
    public OutboundSafetyOptions OutboundSafety { get; } = new();

    /// <summary>Plain-text credentials, missing auth and auth header overrides.</summary>
    public AuthenticationOptions Authentication { get; } = new();

    /// <summary>Retries, execution budget, circuit breaker and concurrency limit.</summary>
    public ResilienceOptions Resilience { get; } = new();

    /// <summary>Whether configuration lookups are cached. Default true.</summary>
    public bool EnableConfigurationCache { get; set; } = true;

    /// <summary>Configuration cache TTL (default 30 s) and size.</summary>
    public ConfigurationCacheOptions Cache { get; } = new();

    /// <summary>Outcome handler timeout and fallback handlers.</summary>
    public OutcomeHookOptions Hooks { get; } = new();

    /// <summary>Event dispatch parallelism, cascade depth and payload size.</summary>
    public EventDispatchOptions Events { get; } = new();

    /// <summary>Trigger condition depth and node limits.</summary>
    public JsonConditionLimits ConditionLimits { get; set; } = JsonConditionLimits.Default;

    /// <summary>Log redaction and size.</summary>
    public LogSanitizerOptions LogSanitizer { get; } = new();

    /// <summary>Checks the settings. Each message names the setting to change.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        void Require(bool ok, string message)
        {
            if (!ok)
            {
                errors.Add(message);
            }
        }

        Require(OutboundSafety.MaxResponseBytes > 0, "OutboundSafety.MaxResponseBytes must be positive.");
        try
        {
            _ = new OutboundRequestPolicy(OutboundSafety);
        }
#pragma warning disable CA1031 // Reported as a validation error.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            errors.Add("OutboundSafety.AllowedInternalRanges: " + ex.Message);
        }

        Require(Resilience.RetryAfterCap >= TimeSpan.Zero, "Resilience.RetryAfterCap must not be negative.");
        Require(Resilience.MaxExecutionBudget > TimeSpan.Zero, "Resilience.MaxExecutionBudget must be positive.");
        Require(Resilience.ExecutionBudget is null || Resilience.ExecutionBudget > TimeSpan.Zero, "Resilience.ExecutionBudget must be positive when set.");
        Require(Resilience.DefaultRetryStatusCodes.All(c => c is >= 100 and <= 599), "Resilience.DefaultRetryStatusCodes must be HTTP status codes (100-599).");
        if (Resilience.CircuitBreaker is { Enabled: true } breaker)
        {
            Require(breaker.FailureRatio is > 0 and <= 1, "Resilience.CircuitBreaker.FailureRatio must be greater than 0 and at most 1.");
            Require(breaker.MinimumThroughput >= 2, "Resilience.CircuitBreaker.MinimumThroughput must be at least 2.");
            Require(breaker.SamplingDuration >= TimeSpan.FromMilliseconds(500), "Resilience.CircuitBreaker.SamplingDuration must be at least 0.5 s.");
            Require(breaker.BreakDuration >= TimeSpan.FromMilliseconds(500), "Resilience.CircuitBreaker.BreakDuration must be at least 0.5 s.");
        }

        if (Resilience.ConcurrencyLimit is { } limit)
        {
            Require(limit.MaxConcurrentRequests >= 1, "Resilience.ConcurrencyLimit.MaxConcurrentRequests must be at least 1.");
            Require(limit.QueueLimit >= 0, "Resilience.ConcurrencyLimit.QueueLimit must not be negative.");
        }

        Require(Cache.TimeToLive >= TimeSpan.Zero, "Cache.TimeToLive must not be negative.");
        Require(Cache.MaxEntries >= 1, "Cache.MaxEntries must be at least 1.");
        Require(Hooks.HandlerTimeout > TimeSpan.Zero, "Hooks.HandlerTimeout must be positive.");
        Require(Events.MaxDegreeOfParallelism >= 1, "Events.MaxDegreeOfParallelism must be at least 1.");
        Require(Events.MaxCascadeDepth >= 0, "Events.MaxCascadeDepth must not be negative.");
        Require(Events.MaxPayloadBytes > 0, "Events.MaxPayloadBytes must be positive.");
        Require(ConditionLimits.MaxDepth >= 1 && ConditionLimits.MaxNodes >= 1, "ConditionLimits.MaxDepth and MaxNodes must be at least 1.");
        Require(LogSanitizer.MaxLoggedBytes > 0, "LogSanitizer.MaxLoggedBytes must be positive.");
        return errors;
    }
}
