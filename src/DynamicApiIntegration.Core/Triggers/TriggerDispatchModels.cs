using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Triggers;

/// <summary>An event to dispatch to its triggers.</summary>
public sealed class EventPublishRequest
{
    /// <summary>The event name, matched case-insensitively by default.</summary>
    public required string EventName { get; init; }

    /// <summary>The JSON payload, or null for none. Conditions and token mappings read it.</summary>
    public string? Payload { get; init; }

    /// <summary>The tenant; when null the registered tenant context accessor is used.</summary>
    public string? TenantId { get; init; }

    /// <summary>Caller tokens; they win over tokens mapped from the payload.</summary>
    public IReadOnlyDictionary<string, object?> Tokens { get; init; } = new Dictionary<string, object?>();

    /// <summary>Names of tokens whose values are sensitive.</summary>
    public IReadOnlyCollection<string> SensitiveTokens { get; init; } = [];

    /// <summary>The correlation id shared by all executions; generated when null.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// The cascade depth, for events published on behalf of an earlier event (for example from an outbox). Events
    /// published while a dispatch is running (from an outcome handler) get the running depth plus one automatically.
    /// </summary>
    public int CascadeDepth { get; init; }
}

/// <summary>Why a matched trigger did not execute.</summary>
public enum TriggerSkipReason
{
    /// <summary>The payload did not satisfy the trigger condition.</summary>
    ConditionNotMet,

    /// <summary>The target subscription is inactive.</summary>
    SubscriptionInactive,

    /// <summary>The target subscription does not exist or is not visible to the tenant.</summary>
    SubscriptionNotFound,
}

/// <summary>A trigger found for the event.</summary>
/// <param name="TriggerId">The trigger id.</param>
/// <param name="Name">The trigger name.</param>
/// <param name="SubscriptionId">The target subscription.</param>
public sealed record MatchedTrigger(Guid TriggerId, string Name, Guid SubscriptionId);

/// <summary>A trigger that did not execute.</summary>
/// <param name="TriggerId">The trigger id.</param>
/// <param name="Name">The trigger name.</param>
/// <param name="Reason">The reason.</param>
public sealed record SkippedTrigger(Guid TriggerId, string Name, TriggerSkipReason Reason);

/// <summary>A subscription executed by a trigger.</summary>
/// <param name="TriggerId">The trigger id.</param>
/// <param name="Name">The trigger name.</param>
/// <param name="Result">The execution result.</param>
public sealed record TriggerExecution(Guid TriggerId, string Name, ExecutionResult Result);

/// <summary>An error that stopped a trigger (or, with no trigger id, the whole dispatch).</summary>
/// <param name="TriggerId">The trigger id, or null for dispatch-level errors.</param>
/// <param name="Name">The trigger name, or null.</param>
/// <param name="Category">The error category.</param>
/// <param name="Message">The message.</param>
public sealed record TriggerError(Guid? TriggerId, string? Name, ErrorCategory Category, string Message);

/// <summary>The outcome of publishing an event.</summary>
public sealed class TriggerDispatchResult
{
    /// <summary>The published event name.</summary>
    public required string EventName { get; init; }

    /// <summary>The correlation id passed to every execution.</summary>
    public required string CorrelationId { get; init; }

    /// <summary>The cascade depth of this dispatch.</summary>
    public int CascadeDepth { get; init; }

    /// <summary>The active triggers found for the event, in dispatch order.</summary>
    public IReadOnlyList<MatchedTrigger> Matched { get; init; } = [];

    /// <summary>The matched triggers that did not execute, with the reason.</summary>
    public IReadOnlyList<SkippedTrigger> Skipped { get; init; } = [];

    /// <summary>One result per executed subscription, in dispatch order.</summary>
    public IReadOnlyList<TriggerExecution> Executions { get; init; } = [];

    /// <summary>Trigger evaluation and dispatch errors.</summary>
    public IReadOnlyList<TriggerError> Errors { get; init; } = [];

    /// <summary>True when there were no errors and every execution succeeded.</summary>
    public bool IsSuccess => Errors.Count == 0 && Executions.All(e => e.Result.IsSuccess);
}

/// <summary>Event dispatch settings.</summary>
public sealed class EventDispatchOptions
{
    /// <summary>The most triggers run at once within a parallel group. Default 4.</summary>
    public int MaxDegreeOfParallelism { get; set; } = 4;

    /// <summary>The deepest allowed cascade (events published while handling events). Default 5.</summary>
    public int MaxCascadeDepth { get; set; } = 5;

    /// <summary>The largest accepted payload, in UTF-8 bytes. Default 1 MB.</summary>
    public int MaxPayloadBytes { get; set; } = 1024 * 1024;

    /// <summary>Whether metrics carry the tenant id as a tag. Off by default; spans always carry it.</summary>
    public bool IncludeTenantInMetrics { get; set; }

    /// <summary>Normalizes published event names before lookup (the store matches case-insensitively). Default: trim.</summary>
    public Func<string, string> NormalizeEventName { get; set; } = name => name.Trim();
}
