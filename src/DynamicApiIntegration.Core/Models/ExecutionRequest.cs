namespace DynamicApiIntegration.Core.Models;

/// <summary>
/// A request to execute one subscription, identified either by endpoint and subscription name or by
/// subscription id. Use <see cref="ForName"/> or <see cref="ForSubscriptionId"/> to create one.
/// </summary>
public sealed class ExecutionRequest
{
    /// <summary>The endpoint name, when executing by name.</summary>
    public string? EndpointName { get; init; }

    /// <summary>The subscription name, when executing by name.</summary>
    public string? SubscriptionName { get; init; }

    /// <summary>The subscription id, when executing by id.</summary>
    public Guid? SubscriptionId { get; init; }

    /// <summary>The tenant to execute for. When null, the registered tenant context accessor is used, if any.</summary>
    public string? TenantId { get; init; }

    /// <summary>Caller-supplied token values. These take precedence over mapped and resolver tokens.</summary>
    public IReadOnlyDictionary<string, object?> Tokens { get; init; } = new Dictionary<string, object?>();

    /// <summary>Names of tokens whose values must be redacted in logs.</summary>
    public IReadOnlyCollection<string> SensitiveTokens { get; init; } = [];

    /// <summary>Runtime extra headers, applied after endpoint and subscription headers.</summary>
    public IReadOnlyList<HeaderEntry> ExtraHeaders { get; init; } = [];

    /// <summary>Optional mode override for this call. It can never exceed the configured mode cap.</summary>
    public ExecutionMode? ModeOverride { get; init; }

    /// <summary>Correlation id; generated when null.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>Caller-supplied idempotency key; when null and idempotency is enabled, one is generated per execution.</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>The trigger that started this execution, when dispatched from an event.</summary>
    public Guid? TriggerId { get; init; }

    /// <summary>The event that started this execution, when dispatched from an event.</summary>
    public string? TriggerEventName { get; init; }

    /// <summary>
    /// Tokens mapped from an event payload. They rank above dynamic resolvers and below <see cref="Tokens"/>; the
    /// built-in <c>TenantId</c> and <c>CorrelationId</c> cannot be overridden by them.
    /// </summary>
    public IReadOnlyDictionary<string, object?>? MappedTokens { get; init; }

    /// <summary>Creates a request that executes a subscription by endpoint and subscription name.</summary>
    /// <param name="endpointName">The endpoint name.</param>
    /// <param name="subscriptionName">The subscription name.</param>
    public static ExecutionRequest ForName(string endpointName, string subscriptionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpointName);
        ArgumentException.ThrowIfNullOrWhiteSpace(subscriptionName);
        return new ExecutionRequest { EndpointName = endpointName, SubscriptionName = subscriptionName };
    }

    /// <summary>Creates a request that executes a subscription by id.</summary>
    /// <param name="subscriptionId">The subscription id.</param>
    public static ExecutionRequest ForSubscriptionId(Guid subscriptionId) =>
        new() { SubscriptionId = subscriptionId };
}
