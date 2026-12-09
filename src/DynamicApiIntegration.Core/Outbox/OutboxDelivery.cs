namespace DynamicApiIntegration.Core.Outbox;

/// <summary>The delivery of one message to one trigger's subscription. Retried, completed or dead-lettered on its own.</summary>
public sealed class OutboxDelivery
{
    /// <summary>Primary key.</summary>
    public Guid Id { get; set; }

    /// <summary>The message.</summary>
    public Guid MessageId { get; set; }

    /// <summary>The trigger that matched when the message was expanded.</summary>
    public Guid TriggerId { get; set; }

    /// <summary>The subscription the trigger targets.</summary>
    public Guid SubscriptionId { get; set; }

    /// <summary>Tokens mapped from the payload when the message was expanded, as a JSON object, or null.</summary>
    public string? MappedTokensJson { get; set; }

    /// <summary>
    /// True when the trigger could not be evaluated at expansion (the delivery was dead-lettered at once). After a requeue,
    /// the worker evaluates the trigger's current condition and token mappings before the attempt.
    /// </summary>
    public bool RequiresEvaluation { get; set; }

    /// <summary>The status.</summary>
    public OutboxDeliveryStatus Status { get; set; } = OutboxDeliveryStatus.Pending;

    /// <summary>Attempts started, counted when the delivery is claimed. Requeue resets it.</summary>
    public int AttemptCount { get; set; }

    /// <summary>When a <see cref="OutboxDeliveryStatus.Scheduled"/> delivery may be claimed again, in UTC.</summary>
    public DateTimeOffset? NextAttemptAtUtc { get; set; }

    /// <summary>The worker holding the lease, while <see cref="OutboxDeliveryStatus.InFlight"/>.</summary>
    public string? LeaseOwner { get; set; }

    /// <summary>When the lease expires and another worker may claim the delivery, in UTC.</summary>
    public DateTimeOffset? LeaseExpiresAtUtc { get; set; }

    /// <summary>The last failure, redacted.</summary>
    public string? LastError { get; set; }

    /// <summary>The execution log record of the last attempt, if one was written.</summary>
    public Guid? LastExecutionLogId { get; set; }

    /// <summary>When the last attempt finished, in UTC.</summary>
    public DateTimeOffset? LastAttemptAtUtc { get; set; }

    /// <summary>When the delivery was written, in UTC.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>When the delivery completed or was skipped, in UTC.</summary>
    public DateTimeOffset? CompletedAtUtc { get; set; }
}
