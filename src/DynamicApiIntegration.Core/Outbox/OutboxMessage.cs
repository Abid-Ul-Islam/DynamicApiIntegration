using DynamicApiIntegration.Core.Models;

namespace DynamicApiIntegration.Core.Outbox;

/// <summary>An event saved in the outbox, delivered later by the delivery worker.</summary>
public sealed class OutboxMessage
{
    /// <summary>Primary key (UUIDv7 recommended for index locality).</summary>
    public Guid Id { get; set; }

    /// <summary>The tenant resolved at enqueue time, or null. Expansion, delivery and partition ordering use it.</summary>
    public string? TenantId { get; set; }

    /// <summary>The event name.</summary>
    public string EventName { get; set; } = string.Empty;

    /// <summary>The JSON payload, or null.</summary>
    public string? Payload { get; set; }

    /// <summary>Messages with the same tenant and partition key are delivered in <see cref="Sequence"/> order. Null means no ordering.</summary>
    public string? PartitionKey { get; set; }

    /// <summary>Monotonic enqueue order, assigned by the store when the message is saved.</summary>
    public long Sequence { get; set; }

    /// <summary>Caller tokens as a JSON object, or null.</summary>
    public string? TokensJson { get; set; }

    /// <summary>Names of sensitive tokens as a JSON array, or null.</summary>
    public string? SensitiveTokensJson { get; set; }

    /// <summary>The caller-supplied idempotency key, or null. Each delivery combines it with its trigger id.</summary>
    public string? IdempotencyKey { get; set; }

    /// <summary>The execution mode override applied to every delivery; it can never exceed the configured mode.</summary>
    public ExecutionMode? ModeOverride { get; set; }

    /// <summary>The cascade depth at enqueue time.</summary>
    public int CascadeDepth { get; set; }

    /// <summary>The correlation id shared by every delivery and attempt; generated at enqueue when the caller gives none.</summary>
    public string? CorrelationId { get; set; }

    /// <summary>The W3C <c>traceparent</c> of the activity that enqueued the message, used to link the delivery span.</summary>
    public string? TraceParent { get; set; }

    /// <summary>The W3C <c>tracestate</c> of the activity that enqueued the message.</summary>
    public string? TraceState { get; set; }

    /// <summary>The status.</summary>
    public OutboxMessageStatus Status { get; set; } = OutboxMessageStatus.Pending;

    /// <summary>When the message was enqueued, in UTC.</summary>
    public DateTimeOffset EnqueuedAtUtc { get; set; }

    /// <summary>When its deliveries were written, in UTC.</summary>
    public DateTimeOffset? ExpandedAtUtc { get; set; }

    /// <summary>
    /// While <see cref="OutboxMessageStatus.Pending"/>: until when the worker that claimed the message for expansion
    /// holds it. Other workers skip the message until then, so only one resolves its triggers.
    /// </summary>
    public DateTimeOffset? ExpansionLeaseExpiresAtUtc { get; set; }

    /// <summary>When the message became <see cref="OutboxMessageStatus.Completed"/>, in UTC. Cleanup reads it.</summary>
    public DateTimeOffset? CompletedAtUtc { get; set; }
}
