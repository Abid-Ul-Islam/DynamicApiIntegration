using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Templating;

/// <summary>What a token resolver knows about the execution it resolves tokens for.</summary>
public sealed class TokenEvaluationContext
{
    /// <summary>The tenant, or null.</summary>
    public string? TenantId { get; init; }

    /// <summary>The endpoint name.</summary>
    public string? EndpointName { get; init; }

    /// <summary>The subscription name.</summary>
    public string? SubscriptionName { get; init; }

    /// <summary>The event that triggered the execution, if any.</summary>
    public string? EventName { get; init; }

    /// <summary>The trigger that started the execution, if any.</summary>
    public Guid? TriggerId { get; init; }

    /// <summary>The correlation id.</summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// The effective mode. Resolvers with side effects (sequences, rate-limited vaults) can return placeholder
    /// values in <see cref="ExecutionMode.Shadow"/> mode.
    /// </summary>
    public ExecutionMode Mode { get; init; } = ExecutionMode.Live;

    /// <summary>
    /// Token names the templates need that no caller or event value supplies. Resolvers should resolve only these.
    /// </summary>
    public IReadOnlyCollection<string> RequestedTokens { get; init; } = [];
}
