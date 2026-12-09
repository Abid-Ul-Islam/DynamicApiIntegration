using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Outbox;

namespace DynamicApiIntegration.Testing;

/// <summary>
/// In-memory <see cref="IOutboxStore"/>, for tests. There is no unit of work: <see cref="EnqueueAsync"/> saves at once.
/// Records are copied on write and on read, and every operation runs under one lock, so claiming is atomic.
/// </summary>
public sealed class InMemoryOutboxStore : IOutboxStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, OutboxMessage> _messages = [];
    private readonly Dictionary<Guid, OutboxDelivery> _deliveries = [];
    private long _sequence;

    /// <summary>The messages saved so far, in sequence order.</summary>
    public IReadOnlyList<OutboxMessage> Messages
    {
        get
        {
            lock (_gate)
            {
                return _messages.Values.OrderBy(m => m.Sequence).Select(Copy).ToList();
            }
        }
    }

    /// <summary>The deliveries saved so far, in message sequence order.</summary>
    public IReadOnlyList<OutboxDelivery> Deliveries
    {
        get
        {
            lock (_gate)
            {
                return _deliveries.Values.OrderBy(d => _messages[d.MessageId].Sequence).ThenBy(d => d.CreatedAtUtc).ThenBy(d => d.Id).Select(Copy).ToList();
            }
        }
    }

    /// <inheritdoc />
    public Task EnqueueAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_messages.ContainsKey(message.Id))
            {
                throw new InvalidOperationException($"Outbox message {message.Id} already exists.");
            }

            message.Sequence = ++_sequence;
            _messages[message.Id] = Copy(message);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OutboxMessage>> ClaimPendingMessagesAsync(int maxCount, DateTimeOffset nowUtc, TimeSpan leaseDuration, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var claimed = _messages.Values
                .Where(m => m.Status == OutboxMessageStatus.Pending && (m.ExpansionLeaseExpiresAtUtc is null || m.ExpansionLeaseExpiresAtUtc <= nowUtc))
                .OrderBy(m => m.Sequence)
                .Take(maxCount)
                .ToList();
            foreach (var message in claimed)
            {
                message.ExpansionLeaseExpiresAtUtc = nowUtc + leaseDuration;
            }

            IReadOnlyList<OutboxMessage> result = claimed.Select(Copy).ToList();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<bool> ExpandAsync(Guid messageId, IReadOnlyList<OutboxDelivery> deliveries, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(deliveries);
        cancellationToken.ThrowIfCancellationRequested();
        if (deliveries.Any(d => d.MessageId != messageId))
        {
            throw new ArgumentException("Every delivery must belong to the expanded message.", nameof(deliveries));
        }

        lock (_gate)
        {
            if (!_messages.TryGetValue(messageId, out var message) || message.Status != OutboxMessageStatus.Pending)
            {
                return Task.FromResult(false);
            }

            if (deliveries.Any(d => _deliveries.ContainsKey(d.Id)) || deliveries.Select(d => d.Id).Distinct().Count() != deliveries.Count)
            {
                throw new InvalidOperationException("An outbox delivery with the same id already exists.");
            }

            foreach (var delivery in deliveries)
            {
                _deliveries[delivery.Id] = Copy(delivery);
            }

            message.ExpandedAtUtc = nowUtc;
            if (deliveries.Count == 0)
            {
                message.Status = OutboxMessageStatus.Completed;
                message.CompletedAtUtc = nowUtc;
            }
            else
            {
                message.Status = OutboxMessageStatus.Expanded;
            }

            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ClaimedOutboxDelivery>> ClaimAsync(OutboxClaimRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(request.Owner);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var now = request.NowUtc;
            var due = _deliveries.Values
                .Where(d => d.Status == OutboxDeliveryStatus.Pending
                    || (d.Status == OutboxDeliveryStatus.InFlight && d.LeaseExpiresAtUtc < now)
                    || (d.Status == OutboxDeliveryStatus.Scheduled && d.NextAttemptAtUtc <= now))
                .OrderBy(d => _messages[d.MessageId].Sequence)
                .ThenBy(d => d.CreatedAtUtc)
                .ThenBy(d => d.Id)
                .Where(d => IsPartitionFree(_messages[d.MessageId], request.DeadLetterPolicy))
                .Take(request.MaxCount)
                .ToList();

            var claimed = new List<ClaimedOutboxDelivery>(due.Count);
            foreach (var delivery in due)
            {
                delivery.Status = OutboxDeliveryStatus.InFlight;
                delivery.LeaseOwner = request.Owner;
                delivery.LeaseExpiresAtUtc = now + request.LeaseDuration;
                delivery.AttemptCount++;
                claimed.Add(new ClaimedOutboxDelivery(Copy(delivery), Copy(_messages[delivery.MessageId])));
            }

            return Task.FromResult<IReadOnlyList<ClaimedOutboxDelivery>>(claimed);
        }
    }

    /// <inheritdoc />
    public Task<bool> CompleteAsync(OutboxAttemptOutcome outcome, bool skipped = false, CancellationToken cancellationToken = default) =>
        Finish(outcome, cancellationToken, delivery =>
        {
            delivery.Status = skipped ? OutboxDeliveryStatus.Skipped : OutboxDeliveryStatus.Completed;
            delivery.CompletedAtUtc = outcome.AttemptedAtUtc;
            delivery.NextAttemptAtUtc = null;
            var message = _messages[delivery.MessageId];
            CompleteIfFinished(message, outcome.AttemptedAtUtc);
        });

    /// <inheritdoc />
    public Task<int> DiscardAsync(OutboxRequeueFilter filter, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var discarded = _deliveries.Values.Where(d => d.Status == OutboxDeliveryStatus.DeadLettered && Matches(filter, d)).ToList();
            foreach (var delivery in discarded)
            {
                delivery.Status = OutboxDeliveryStatus.Discarded;
                delivery.CompletedAtUtc = nowUtc;
                delivery.NextAttemptAtUtc = null;
            }

            foreach (var messageId in discarded.Select(d => d.MessageId).Distinct())
            {
                CompleteIfFinished(_messages[messageId], nowUtc);
            }

            return Task.FromResult(discarded.Count);
        }
    }

    private void CompleteIfFinished(OutboxMessage message, DateTimeOffset nowUtc)
    {
        if (message.Status == OutboxMessageStatus.Expanded
            && _deliveries.Values.Where(d => d.MessageId == message.Id).All(d => d.Status is OutboxDeliveryStatus.Completed or OutboxDeliveryStatus.Skipped or OutboxDeliveryStatus.Discarded))
        {
            message.Status = OutboxMessageStatus.Completed;
            message.CompletedAtUtc = nowUtc;
        }
    }

    /// <inheritdoc />
    public Task<bool> ScheduleAsync(OutboxAttemptOutcome outcome, DateTimeOffset nextAttemptAtUtc, CancellationToken cancellationToken = default) =>
        Finish(outcome, cancellationToken, delivery =>
        {
            delivery.Status = OutboxDeliveryStatus.Scheduled;
            delivery.NextAttemptAtUtc = nextAttemptAtUtc;
        });

    /// <inheritdoc />
    public Task<bool> DeadLetterAsync(OutboxAttemptOutcome outcome, CancellationToken cancellationToken = default) =>
        Finish(outcome, cancellationToken, delivery =>
        {
            delivery.Status = OutboxDeliveryStatus.DeadLettered;
            delivery.NextAttemptAtUtc = null;
        });

    /// <inheritdoc />
    public Task<int> RequeueAsync(OutboxRequeueFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var count = 0;
            foreach (var delivery in _deliveries.Values.Where(d => d.Status == OutboxDeliveryStatus.DeadLettered && Matches(filter, d)))
            {
                delivery.Status = OutboxDeliveryStatus.Pending;
                delivery.AttemptCount = 0;
                delivery.NextAttemptAtUtc = null;
                delivery.LeaseOwner = null;
                delivery.LeaseExpiresAtUtc = null;
                count++;
            }

            return Task.FromResult(count);
        }
    }

    /// <inheritdoc />
    public Task<int> PurgeAsync(DateTimeOffset completedBeforeUtc, int maxCount, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var expired = _messages.Values
                .Where(m => m.Status == OutboxMessageStatus.Completed && m.CompletedAtUtc < completedBeforeUtc)
                .OrderBy(m => m.Sequence)
                .Take(maxCount)
                .Select(m => m.Id)
                .ToList();
            foreach (var id in expired)
            {
                _messages.Remove(id);
                foreach (var deliveryId in _deliveries.Values.Where(d => d.MessageId == id).Select(d => d.Id).ToList())
                {
                    _deliveries.Remove(deliveryId);
                }
            }

            return Task.FromResult(expired.Count);
        }
    }

    /// <inheritdoc />
    public Task<OutboxStatistics> GetStatisticsAsync(OutboxDeadLetterPolicy deadLetterPolicy, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var waiting = _deliveries.Values
                .Where(d => d.Status is OutboxDeliveryStatus.Pending or OutboxDeliveryStatus.InFlight or OutboxDeliveryStatus.Scheduled)
                .Select(d => d.MessageId)
                .ToHashSet();
            var pending = _messages.Values.Count(m => m.Status == OutboxMessageStatus.Pending || waiting.Contains(m.Id));
            var dead = _deliveries.Values.Where(d => d.Status == OutboxDeliveryStatus.DeadLettered).ToList();
            var blocked = deadLetterPolicy == OutboxDeadLetterPolicy.Skip
                ? 0
                : dead.Select(d => _messages[d.MessageId]).Where(m => m.PartitionKey is not null).Select(m => (m.TenantId, m.PartitionKey)).Distinct().Count();
            return Task.FromResult(new OutboxStatistics(pending, dead.Count, blocked));
        }
    }

    private Task<bool> Finish(OutboxAttemptOutcome outcome, CancellationToken cancellationToken, Action<OutboxDelivery> apply)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_deliveries.TryGetValue(outcome.DeliveryId, out var delivery)
                || delivery.Status != OutboxDeliveryStatus.InFlight
                || !string.Equals(delivery.LeaseOwner, outcome.LeaseOwner, StringComparison.Ordinal))
            {
                return Task.FromResult(false);
            }

            delivery.LeaseOwner = null;
            delivery.LeaseExpiresAtUtc = null;
            delivery.LastAttemptAtUtc = outcome.AttemptedAtUtc;
            delivery.LastError = outcome.Error;
            delivery.LastExecutionLogId = outcome.ExecutionLogId;
            apply(delivery);
            return Task.FromResult(true);
        }
    }

    private bool IsPartitionFree(OutboxMessage message, OutboxDeadLetterPolicy policy)
    {
        if (message.PartitionKey is null)
        {
            return true;
        }

        var earlier = _messages.Values
            .Where(m => m.Sequence < message.Sequence
                && string.Equals(m.TenantId, message.TenantId, StringComparison.Ordinal)
                && string.Equals(m.PartitionKey, message.PartitionKey, StringComparison.Ordinal))
            .Select(m => m.Id)
            .ToHashSet();
        if (earlier.Count == 0)
        {
            return true;
        }

        return !_messages.Values.Any(m => earlier.Contains(m.Id) && m.Status == OutboxMessageStatus.Pending)
            && !_deliveries.Values.Any(d => earlier.Contains(d.MessageId) && d.Status switch
            {
                OutboxDeliveryStatus.Pending or OutboxDeliveryStatus.InFlight or OutboxDeliveryStatus.Scheduled => true,
                OutboxDeliveryStatus.DeadLettered => policy == OutboxDeadLetterPolicy.Block,
                _ => false,
            });
    }

    private bool Matches(OutboxRequeueFilter filter, OutboxDelivery delivery) =>
        (filter.DeliveryIds is null || filter.DeliveryIds.Contains(delivery.Id))
        && (filter.EventName is null || string.Equals(_messages[delivery.MessageId].EventName, filter.EventName, StringComparison.OrdinalIgnoreCase))
        && (filter.SubscriptionId is null || delivery.SubscriptionId == filter.SubscriptionId)
        && (filter.FromUtc is null || delivery.LastAttemptAtUtc >= filter.FromUtc)
        && (filter.ToUtc is null || delivery.LastAttemptAtUtc < filter.ToUtc);

    private static OutboxMessage Copy(OutboxMessage m) => new()
    {
        Id = m.Id,
        TenantId = m.TenantId,
        EventName = m.EventName,
        Payload = m.Payload,
        PartitionKey = m.PartitionKey,
        Sequence = m.Sequence,
        TokensJson = m.TokensJson,
        SensitiveTokensJson = m.SensitiveTokensJson,
        IdempotencyKey = m.IdempotencyKey,
        ModeOverride = m.ModeOverride,
        CascadeDepth = m.CascadeDepth,
        CorrelationId = m.CorrelationId,
        TraceParent = m.TraceParent,
        TraceState = m.TraceState,
        Status = m.Status,
        EnqueuedAtUtc = m.EnqueuedAtUtc,
        ExpandedAtUtc = m.ExpandedAtUtc,
        ExpansionLeaseExpiresAtUtc = m.ExpansionLeaseExpiresAtUtc,
        CompletedAtUtc = m.CompletedAtUtc,
    };

    private static OutboxDelivery Copy(OutboxDelivery d) => new()
    {
        Id = d.Id,
        MessageId = d.MessageId,
        TriggerId = d.TriggerId,
        SubscriptionId = d.SubscriptionId,
        MappedTokensJson = d.MappedTokensJson,
        RequiresEvaluation = d.RequiresEvaluation,
        Status = d.Status,
        AttemptCount = d.AttemptCount,
        NextAttemptAtUtc = d.NextAttemptAtUtc,
        LeaseOwner = d.LeaseOwner,
        LeaseExpiresAtUtc = d.LeaseExpiresAtUtc,
        LastError = d.LastError,
        LastExecutionLogId = d.LastExecutionLogId,
        LastAttemptAtUtc = d.LastAttemptAtUtc,
        CreatedAtUtc = d.CreatedAtUtc,
        CompletedAtUtc = d.CompletedAtUtc,
    };
}
