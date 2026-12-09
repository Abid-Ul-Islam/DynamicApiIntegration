using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>
/// Saves events for durable, at-least-once delivery. The message is written through the application's unit of work,
/// so it is saved only if the application's transaction commits. Use it in place of
/// <see cref="Triggers.IApiEventDispatcher.PublishAsync"/> wherever a call must survive a crash.
/// </summary>
public interface IApiEventOutbox
{
    /// <summary>
    /// Adds the event to the outbox without saving and without network I/O; the application's save commits it. Throws a
    /// validation exception, before writing anything, for an empty event name or a payload over the size limit.
    /// </summary>
    /// <param name="request">The event.</param>
    /// <param name="cancellationToken">Cancels the enqueue.</param>
    /// <returns>The message id.</returns>
    Task<Guid> EnqueueAsync(OutboxEnqueueRequest request, CancellationToken cancellationToken = default);
}

/// <summary>An event to save in the outbox.</summary>
public sealed class OutboxEnqueueRequest
{
    /// <summary>The event name.</summary>
    public required string EventName { get; init; }

    /// <summary>The JSON payload, or null for none.</summary>
    public string? Payload { get; init; }

    /// <summary>Messages with the same tenant and partition key are delivered in enqueue order. Null means no ordering.</summary>
    public string? PartitionKey { get; init; }

    /// <summary>The tenant; when null the registered tenant context accessor is used.</summary>
    public string? TenantId { get; init; }

    /// <summary>Caller tokens; they must serialize to JSON. They win over tokens mapped from the payload.</summary>
    public IReadOnlyDictionary<string, object?> Tokens { get; init; } = new Dictionary<string, object?>();

    /// <summary>Names of tokens whose values are sensitive.</summary>
    public IReadOnlyCollection<string> SensitiveTokens { get; init; } = [];

    /// <summary>An idempotency key; each delivery combines it with its trigger id. When null, one is derived from the message and trigger ids.</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>A mode override for every delivery. It can never exceed the configured mode.</summary>
    public ExecutionMode? ModeOverride { get; init; }

    /// <summary>The correlation id shared by every delivery; generated when null.</summary>
    public string? CorrelationId { get; init; }
}
