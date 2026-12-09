using DynamicApiIntegration.Core.Outbox;

namespace DynamicApiIntegration.Core.Abstractions.Stores;

/// <summary>
/// Persists outbox messages and their deliveries.
/// <para>
/// <see cref="EnqueueAsync"/> must take part in the caller's unit of work: it adds the message without committing, so
/// the message is saved only if the caller's transaction commits. Every other method is called by the delivery worker,
/// commits on its own, and must never save the caller's pending changes.
/// </para>
/// <para>
/// Claiming must be atomic: when several workers claim at once, each delivery goes to at most one of them. A delivery
/// whose message has a partition key is claimable only when no earlier message (lower <see cref="OutboxMessage.Sequence"/>)
/// with the same tenant and partition key is still pending expansion or has a delivery that is pending, in flight or
/// scheduled; under <see cref="OutboxDeadLetterPolicy.Block"/>, a dead-lettered delivery also holds the partition.
/// </para>
/// </summary>
public interface IOutboxStore
{
    /// <summary>
    /// Adds a pending message to the caller's unit of work, without committing it, and assigns its
    /// <see cref="OutboxMessage.Sequence"/> (at the latest when the caller commits).
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="cancellationToken">Cancels the enqueue.</param>
    Task EnqueueAsync(OutboxMessage message, CancellationToken cancellationToken = default);

    /// <summary>
    /// Claims messages waiting for expansion, oldest (lowest sequence) first, by setting their
    /// <see cref="OutboxMessage.ExpansionLeaseExpiresAtUtc"/>. Messages another worker holds under an unexpired lease
    /// are skipped; a message is returned to at most one caller per lease.
    /// </summary>
    /// <param name="maxCount">The most messages to claim.</param>
    /// <param name="nowUtc">The current time, in UTC.</param>
    /// <param name="leaseDuration">How long the claim holds.</param>
    /// <param name="cancellationToken">Cancels the claim.</param>
    Task<IReadOnlyList<OutboxMessage>> ClaimPendingMessagesAsync(int maxCount, DateTimeOffset nowUtc, TimeSpan leaseDuration, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes a message's deliveries and marks it expanded, in one transaction, only if the message is still
    /// <see cref="OutboxMessageStatus.Pending"/>. With no deliveries the message is marked completed instead.
    /// </summary>
    /// <param name="messageId">The message.</param>
    /// <param name="deliveries">The deliveries, one per matched trigger; each must name <paramref name="messageId"/>.</param>
    /// <param name="nowUtc">The current time, in UTC.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>False when the message was already expanded (by another worker) or no longer exists; nothing is written.</returns>
    Task<bool> ExpandAsync(Guid messageId, IReadOnlyList<OutboxDelivery> deliveries, DateTimeOffset nowUtc, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically claims due deliveries: pending ones, scheduled ones whose next attempt time has come, and in-flight ones
    /// whose lease has expired, subject to partition ordering. Claimed deliveries become in flight with the caller's lease,
    /// and their attempt count goes up by one. Oldest messages are claimed first.
    /// </summary>
    /// <param name="request">The claim.</param>
    /// <param name="cancellationToken">Cancels the claim.</param>
    Task<IReadOnlyList<ClaimedOutboxDelivery>> ClaimAsync(OutboxClaimRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks an in-flight delivery completed (or skipped) and releases its lease. When every delivery of its message is
    /// completed or skipped, marks the message completed too.
    /// </summary>
    /// <param name="outcome">The attempt.</param>
    /// <param name="skipped">True when the delivery finished without an HTTP call.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>False, writing nothing, when the delivery is not in flight under <see cref="OutboxAttemptOutcome.LeaseOwner"/>.</returns>
    Task<bool> CompleteAsync(OutboxAttemptOutcome outcome, bool skipped = false, CancellationToken cancellationToken = default);

    /// <summary>Schedules an in-flight delivery for another attempt and releases its lease.</summary>
    /// <param name="outcome">The failed attempt.</param>
    /// <param name="nextAttemptAtUtc">When it may be claimed again.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>False, writing nothing, when the delivery is not in flight under <see cref="OutboxAttemptOutcome.LeaseOwner"/>.</returns>
    Task<bool> ScheduleAsync(OutboxAttemptOutcome outcome, DateTimeOffset nextAttemptAtUtc, CancellationToken cancellationToken = default);

    /// <summary>Dead-letters an in-flight delivery and releases its lease.</summary>
    /// <param name="outcome">The failed attempt.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>False, writing nothing, when the delivery is not in flight under <see cref="OutboxAttemptOutcome.LeaseOwner"/>.</returns>
    Task<bool> DeadLetterAsync(OutboxAttemptOutcome outcome, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns dead-lettered deliveries matching the filter to pending, with the attempt count reset to zero. The
    /// message, and so the idempotency key, is unchanged.
    /// </summary>
    /// <param name="filter">Which dead letters to requeue.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The number of deliveries requeued.</returns>
    Task<int> RequeueAsync(OutboxRequeueFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks dead-lettered deliveries matching the filter <see cref="OutboxDeliveryStatus.Discarded"/>, finished at
    /// <paramref name="nowUtc"/> with their last error kept. A message whose deliveries are then all finished
    /// (completed, skipped or discarded) completes, so it no longer holds its partition and cleanup can delete it.
    /// </summary>
    /// <param name="filter">Which dead letters to discard.</param>
    /// <param name="nowUtc">The current time.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The number of deliveries discarded.</returns>
    Task<int> DiscardAsync(OutboxRequeueFilter filter, DateTimeOffset nowUtc, CancellationToken cancellationToken = default);

    /// <summary>Deletes completed messages, with their deliveries, that completed before the cutoff.</summary>
    /// <param name="completedBeforeUtc">The cutoff.</param>
    /// <param name="maxCount">The most messages to delete in this call.</param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    /// <returns>The number of messages deleted.</returns>
    Task<int> PurgeAsync(DateTimeOffset completedBeforeUtc, int maxCount, CancellationToken cancellationToken = default);

    /// <summary>Counts the outbox backlog, for metrics and health checks.</summary>
    /// <param name="deadLetterPolicy">The policy in force; under <see cref="OutboxDeadLetterPolicy.Skip"/> no partition is blocked.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<OutboxStatistics> GetStatisticsAsync(OutboxDeadLetterPolicy deadLetterPolicy, CancellationToken cancellationToken = default);
}
