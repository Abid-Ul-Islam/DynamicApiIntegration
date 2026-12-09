namespace DynamicApiIntegration.Core.Outbox;

/// <summary>The lifecycle of an outbox message.</summary>
public enum OutboxMessageStatus
{
    /// <summary>Saved, but its triggers have not been resolved into deliveries yet.</summary>
    Pending = 0,

    /// <summary>Its deliveries are written; at least one is not finished.</summary>
    Expanded = 1,

    /// <summary>Every delivery completed or was skipped, or the message matched no trigger. Eligible for cleanup.</summary>
    Completed = 2,
}

/// <summary>The lifecycle of one delivery (one trigger of one message).</summary>
public enum OutboxDeliveryStatus
{
    /// <summary>Waiting for its first attempt, or requeued.</summary>
    Pending = 0,

    /// <summary>Claimed by a worker that holds its lease.</summary>
    InFlight = 1,

    /// <summary>Failed with a retryable outcome; waiting for its next attempt time.</summary>
    Scheduled = 2,

    /// <summary>Delivered successfully.</summary>
    Completed = 3,

    /// <summary>Finished without an HTTP call, for example because the execution mode resolved to Off.</summary>
    Skipped = 4,

    /// <summary>Failed for good; kept until an operator requeues or discards it.</summary>
    DeadLettered = 5,

    /// <summary>A dead letter an operator discarded: finished without delivery, so it no longer holds its partition.</summary>
    Discarded = 6,
}

/// <summary>What a dead-lettered delivery does to later messages with the same partition key.</summary>
public enum OutboxDeadLetterPolicy
{
    /// <summary>Later messages wait until the dead-letter is requeued and completed.</summary>
    Block = 0,

    /// <summary>Later messages proceed.</summary>
    Skip = 1,
}
