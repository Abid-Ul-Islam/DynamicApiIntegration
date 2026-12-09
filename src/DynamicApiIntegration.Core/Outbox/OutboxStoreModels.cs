namespace DynamicApiIntegration.Core.Outbox;

/// <summary>A worker's request to claim deliveries.</summary>
public sealed class OutboxClaimRequest
{
    /// <summary>The worker's lease owner id.</summary>
    public required string Owner { get; init; }

    /// <summary>The current time, in UTC.</summary>
    public required DateTimeOffset NowUtc { get; init; }

    /// <summary>How long the lease lasts.</summary>
    public required TimeSpan LeaseDuration { get; init; }

    /// <summary>The most deliveries to claim.</summary>
    public required int MaxCount { get; init; }

    /// <summary>Whether a dead-lettered delivery holds back later messages in its partition.</summary>
    public OutboxDeadLetterPolicy DeadLetterPolicy { get; init; } = OutboxDeadLetterPolicy.Block;
}

/// <summary>A delivery claimed by a worker, with its message.</summary>
/// <param name="Delivery">The delivery, as claimed (in flight, lease and attempt count set).</param>
/// <param name="Message">Its message.</param>
public sealed record ClaimedOutboxDelivery(OutboxDelivery Delivery, OutboxMessage Message);

/// <summary>The result of one attempt, recorded by the worker that holds the lease.</summary>
/// <param name="DeliveryId">The delivery.</param>
/// <param name="LeaseOwner">The worker that claimed it. The store ignores the outcome when another worker holds the lease.</param>
/// <param name="AttemptedAtUtc">When the attempt finished, in UTC.</param>
public sealed record OutboxAttemptOutcome(Guid DeliveryId, string LeaseOwner, DateTimeOffset AttemptedAtUtc)
{
    /// <summary>The execution log record of the attempt, if one was written.</summary>
    public Guid? ExecutionLogId { get; init; }

    /// <summary>The failure, redacted, or null on success.</summary>
    public string? Error { get; init; }
}

/// <summary>Selects dead-lettered deliveries to requeue or discard. Every criterion given must match; an empty filter selects every dead letter.</summary>
public sealed class OutboxRequeueFilter
{
    /// <summary>Only these deliveries.</summary>
    public IReadOnlyCollection<Guid>? DeliveryIds { get; init; }

    /// <summary>Only deliveries of messages with this event name, matched case-insensitively.</summary>
    public string? EventName { get; init; }

    /// <summary>Only deliveries to this subscription.</summary>
    public Guid? SubscriptionId { get; init; }

    /// <summary>Only deliveries whose last attempt finished at or after this time.</summary>
    public DateTimeOffset? FromUtc { get; init; }

    /// <summary>Only deliveries whose last attempt finished before this time.</summary>
    public DateTimeOffset? ToUtc { get; init; }

    /// <summary>Requeues the given deliveries.</summary>
    /// <param name="deliveryIds">The delivery ids.</param>
    public static OutboxRequeueFilter ForIds(params Guid[] deliveryIds) => new() { DeliveryIds = deliveryIds };
}

/// <summary>The outbox backlog at one moment.</summary>
/// <param name="PendingMessages">Messages not yet expanded, or with a delivery that is pending, in flight or scheduled.</param>
/// <param name="DeadLetteredDeliveries">Deliveries in the dead-letter state.</param>
/// <param name="BlockedPartitions">
/// Distinct (tenant, partition key) pairs holding a dead-lettered delivery under <see cref="OutboxDeadLetterPolicy.Block"/>;
/// later messages in them are not delivered until the dead letter is requeued and completed.
/// </param>
public sealed record OutboxStatistics(long PendingMessages, long DeadLetteredDeliveries, long BlockedPartitions);
