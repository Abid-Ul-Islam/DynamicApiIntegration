using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Outbox;
using Microsoft.EntityFrameworkCore;

namespace DynamicApiIntegration.EntityFrameworkCore;

/// <summary>
/// The EF Core outbox store. <see cref="EnqueueAsync"/> adds the message to the application's own scoped context and
/// does not save, so the message commits or rolls back with the application's changes. Everything else uses short-lived
/// contexts from <see cref="IDbContextFactory{TContext}"/>. Every state change is a conditional update on the state it
/// was read with (concurrency tokens on status, attempt count and lease owner), so two workers never both claim a
/// delivery and a worker whose lease expired cannot record an outcome.
/// </summary>
/// <typeparam name="TContext">A context with the outbox mappings applied.</typeparam>
public sealed class EntityFrameworkOutboxStore<TContext> : IOutboxStore
    where TContext : DbContext
{
    private const int MaxClaimRounds = 5;

    private readonly IDbContextFactory<TContext> _contextFactory;
    private readonly TContext? _unitOfWork;

    /// <summary>Creates the store.</summary>
    /// <param name="contextFactory">Creates the worker's contexts.</param>
    /// <param name="unitOfWork">The application's scoped context, which enqueued messages join. Required to enqueue.</param>
    public EntityFrameworkOutboxStore(IDbContextFactory<TContext> contextFactory, TContext? unitOfWork = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _unitOfWork = unitOfWork;
    }

    /// <inheritdoc />
    /// <remarks>Adds the message to the scoped context; it is written when the application saves that context.</remarks>
    public Task EnqueueAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        if (_unitOfWork is null)
        {
            throw new InvalidOperationException(
                $"The outbox has no {typeof(TContext).Name} to enqueue into. Register the context as a scoped service " +
                $"(services.AddDbContextFactory<{typeof(TContext).Name}>(...) does this) and resolve IApiEventOutbox from the same scope.");
        }

        _unitOfWork.Set<OutboxMessage>().Add(message);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<OutboxMessage>> ClaimPendingMessagesAsync(int maxCount, DateTimeOffset nowUtc, TimeSpan leaseDuration, CancellationToken cancellationToken = default) =>
        UseAsync<IReadOnlyList<OutboxMessage>>(
            async c =>
            {
                var candidates = await c.Set<OutboxMessage>()
                    .Where(m => m.Status == OutboxMessageStatus.Pending && (m.ExpansionLeaseExpiresAtUtc == null || m.ExpansionLeaseExpiresAtUtc <= nowUtc))
                    .OrderBy(m => m.Sequence)
                    .Take(maxCount)
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var message in candidates)
                {
                    message.ExpansionLeaseExpiresAtUtc = nowUtc + leaseDuration;
                }

                // The lease column is a concurrency token: a message another worker claimed first is dropped.
                return await SaveWinnersAsync(c, candidates, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<bool> ExpandAsync(Guid messageId, IReadOnlyList<OutboxDelivery> deliveries, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(deliveries);
        if (deliveries.Any(d => d.MessageId != messageId))
        {
            throw new ArgumentException("Every delivery must belong to the expanded message.", nameof(deliveries));
        }

        return UseAsync(
            async c =>
            {
                var message = await c.Set<OutboxMessage>().FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken).ConfigureAwait(false);
                if (message is null || message.Status != OutboxMessageStatus.Pending)
                {
                    return false;
                }

                message.ExpandedAtUtc = nowUtc;
                message.Status = deliveries.Count == 0 ? OutboxMessageStatus.Completed : OutboxMessageStatus.Expanded;
                message.CompletedAtUtc = deliveries.Count == 0 ? nowUtc : null;
                c.Set<OutboxDelivery>().AddRange(deliveries.Select(Copy));
                try
                {
                    await c.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    return true;
                }
                catch (DbUpdateConcurrencyException)
                {
                    return false;
                }
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ClaimedOutboxDelivery>> ClaimAsync(OutboxClaimRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(request.Owner);
        return UseAsync<IReadOnlyList<ClaimedOutboxDelivery>>(
            async c =>
            {
                // Rows another worker claimed first are lost; try the next candidates while there is room, so contention
                // does not leave deliveries waiting for the next poll. Each round's losers are already in flight elsewhere.
                var won = new List<OutboxDelivery>();
                for (var round = 0; round < MaxClaimRounds && won.Count < request.MaxCount; round++)
                {
                    c.ChangeTracker.Clear();
                    var candidates = await FindClaimableAsync(c, request, request.MaxCount - won.Count, cancellationToken).ConfigureAwait(false);
                    if (candidates.Count == 0)
                    {
                        break;
                    }

                    foreach (var delivery in candidates)
                    {
                        delivery.Status = OutboxDeliveryStatus.InFlight;
                        delivery.LeaseOwner = request.Owner;
                        delivery.LeaseExpiresAtUtc = request.NowUtc + request.LeaseDuration;
                        delivery.AttemptCount++;
                    }

                    var saved = await SaveWinnersAsync(c, candidates, cancellationToken).ConfigureAwait(false);
                    won.AddRange(saved);
                    if (saved.Count == candidates.Count)
                    {
                        break;
                    }
                }

                if (won.Count == 0)
                {
                    return [];
                }

                var messageIds = won.Select(d => d.MessageId).Distinct().ToList();
                var owners = await c.Set<OutboxMessage>().AsNoTracking().Where(m => messageIds.Contains(m.Id))
                    .ToDictionaryAsync(m => m.Id, cancellationToken).ConfigureAwait(false);
                return won.Select(d => new ClaimedOutboxDelivery(Copy(d), owners[d.MessageId])).ToList();
            },
            cancellationToken);
    }

    /// <summary>Due deliveries whose partition is free, oldest message first (spec: partition ordering).</summary>
    private static Task<List<OutboxDelivery>> FindClaimableAsync(DbContext c, OutboxClaimRequest request, int maxCount, CancellationToken cancellationToken)
    {
        var now = request.NowUtc;
        var block = request.DeadLetterPolicy == OutboxDeadLetterPolicy.Block;
        var messages = c.Set<OutboxMessage>();
        var deliveries = c.Set<OutboxDelivery>();
        return (
            from d in deliveries
            join m in messages on d.MessageId equals m.Id
            where d.Status == OutboxDeliveryStatus.Pending
                || (d.Status == OutboxDeliveryStatus.Scheduled && d.NextAttemptAtUtc <= now)
                || (d.Status == OutboxDeliveryStatus.InFlight && d.LeaseExpiresAtUtc < now)
            // A completed message has no open deliveries; excluding it lets the query skip the retained history.
            where m.PartitionKey == null || !messages.Any(e =>
                e.PartitionKey == m.PartitionKey && e.TenantId == m.TenantId && e.Sequence < m.Sequence
                && e.Status != OutboxMessageStatus.Completed
                && (e.Status == OutboxMessageStatus.Pending || deliveries.Any(x => x.MessageId == e.Id
                    && (x.Status == OutboxDeliveryStatus.Pending || x.Status == OutboxDeliveryStatus.InFlight
                        || x.Status == OutboxDeliveryStatus.Scheduled || (block && x.Status == OutboxDeliveryStatus.DeadLettered)))))
            orderby m.Sequence, d.CreatedAtUtc, d.Id
            select d).Take(maxCount).ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> CompleteAsync(OutboxAttemptOutcome outcome, bool skipped = false, CancellationToken cancellationToken = default)
    {
        Guid messageId = default;
        var finished = await FinishAsync(outcome, cancellationToken, delivery =>
        {
            delivery.Status = skipped ? OutboxDeliveryStatus.Skipped : OutboxDeliveryStatus.Completed;
            delivery.CompletedAtUtc = outcome.AttemptedAtUtc;
            delivery.NextAttemptAtUtc = null;
            messageId = delivery.MessageId;
        }).ConfigureAwait(false);
        if (finished)
        {
            // A separate step after the delivery commits: whichever worker commits the message's last delivery sees
            // every other delivery finished. Purge completes any message left behind by a crash between the two steps.
            await UseAsync(c => CompleteMessagesAsync(c, c.Set<OutboxMessage>().Where(m => m.Id == messageId), 1, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        return finished;
    }

    /// <inheritdoc />
    public Task<bool> ScheduleAsync(OutboxAttemptOutcome outcome, DateTimeOffset nextAttemptAtUtc, CancellationToken cancellationToken = default) =>
        FinishAsync(outcome, cancellationToken, delivery =>
        {
            delivery.Status = OutboxDeliveryStatus.Scheduled;
            delivery.NextAttemptAtUtc = nextAttemptAtUtc;
        });

    /// <inheritdoc />
    public Task<bool> DeadLetterAsync(OutboxAttemptOutcome outcome, CancellationToken cancellationToken = default) =>
        FinishAsync(outcome, cancellationToken, delivery =>
        {
            delivery.Status = OutboxDeliveryStatus.DeadLettered;
            delivery.NextAttemptAtUtc = null;
        });

    /// <inheritdoc />
    public Task<int> RequeueAsync(OutboxRequeueFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return UseAsync(
            async c =>
            {
                var dead = await DeadLetters(c, filter).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var delivery in dead)
                {
                    delivery.Status = OutboxDeliveryStatus.Pending;
                    delivery.AttemptCount = 0;
                    delivery.NextAttemptAtUtc = null;
                    delivery.LeaseOwner = null;
                    delivery.LeaseExpiresAtUtc = null;
                }

                return (await SaveWinnersAsync(c, dead, cancellationToken).ConfigureAwait(false)).Count;
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> DiscardAsync(OutboxRequeueFilter filter, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return UseAsync(
            async c =>
            {
                var dead = await DeadLetters(c, filter).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var delivery in dead)
                {
                    delivery.Status = OutboxDeliveryStatus.Discarded;
                    delivery.CompletedAtUtc = nowUtc;
                    delivery.NextAttemptAtUtc = null;
                }

                var discarded = await SaveWinnersAsync(c, dead, cancellationToken).ConfigureAwait(false);
                var messageIds = discarded.Select(d => d.MessageId).Distinct().ToList();
                if (messageIds.Count > 0)
                {
                    c.ChangeTracker.Clear();
                    await CompleteMessagesAsync(c, c.Set<OutboxMessage>().Where(m => messageIds.Contains(m.Id)), messageIds.Count, cancellationToken).ConfigureAwait(false);
                }

                return discarded.Count;
            },
            cancellationToken);
    }

    private static IQueryable<OutboxDelivery> DeadLetters(DbContext c, OutboxRequeueFilter filter)
    {
        var query = c.Set<OutboxDelivery>().Where(d => d.Status == OutboxDeliveryStatus.DeadLettered);
        if (filter.DeliveryIds is not null)
        {
            var ids = filter.DeliveryIds.ToList();
            query = query.Where(d => ids.Contains(d.Id));
        }

        if (filter.EventName is not null)
        {
            var eventName = filter.EventName;
            query = query.Where(d => c.Set<OutboxMessage>().Any(m => m.Id == d.MessageId && m.EventName == eventName));
        }

        if (filter.SubscriptionId is { } subscriptionId)
        {
            query = query.Where(d => d.SubscriptionId == subscriptionId);
        }

        if (filter.FromUtc is { } from)
        {
            query = query.Where(d => d.LastAttemptAtUtc >= from);
        }

        if (filter.ToUtc is { } to)
        {
            query = query.Where(d => d.LastAttemptAtUtc < to);
        }

        return query;
    }

    /// <inheritdoc />
    public Task<int> PurgeAsync(DateTimeOffset completedBeforeUtc, int maxCount, CancellationToken cancellationToken = default) =>
        UseAsync(
            async c =>
            {
                // Complete messages whose last outcome was recorded but whose own completion was lost (a crash between the steps).
                await CompleteMessagesAsync(
                    c,
                    c.Set<OutboxMessage>(),
                    maxCount,
                    cancellationToken).ConfigureAwait(false);

                var expired = await c.Set<OutboxMessage>()
                    .Where(m => m.Status == OutboxMessageStatus.Completed && m.CompletedAtUtc < completedBeforeUtc)
                    .OrderBy(m => m.Sequence)
                    .Take(maxCount)
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                if (expired.Count == 0)
                {
                    return 0;
                }

                var ids = expired.Select(m => m.Id).ToList();
                c.Set<OutboxDelivery>().RemoveRange(await c.Set<OutboxDelivery>().Where(d => ids.Contains(d.MessageId)).ToListAsync(cancellationToken).ConfigureAwait(false));
                c.Set<OutboxMessage>().RemoveRange(expired);
                return (await SaveWinnersAsync(c, expired, cancellationToken).ConfigureAwait(false)).Count;
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<OutboxStatistics> GetStatisticsAsync(OutboxDeadLetterPolicy deadLetterPolicy, CancellationToken cancellationToken = default) =>
        UseAsync(
            async c =>
            {
                var messages = c.Set<OutboxMessage>();
                var deliveries = c.Set<OutboxDelivery>();
                var pending = await messages.LongCountAsync(
                    m => m.Status != OutboxMessageStatus.Completed && (m.Status == OutboxMessageStatus.Pending || deliveries.Any(d => d.MessageId == m.Id
                        && (d.Status == OutboxDeliveryStatus.Pending || d.Status == OutboxDeliveryStatus.InFlight || d.Status == OutboxDeliveryStatus.Scheduled))),
                    cancellationToken).ConfigureAwait(false);
                var dead = await deliveries.LongCountAsync(d => d.Status == OutboxDeliveryStatus.DeadLettered, cancellationToken).ConfigureAwait(false);
                var blocked = deadLetterPolicy != OutboxDeadLetterPolicy.Block ? 0 : await (
                    from d in deliveries
                    join m in messages on d.MessageId equals m.Id
                    where d.Status == OutboxDeliveryStatus.DeadLettered && m.PartitionKey != null
                    select new { m.TenantId, m.PartitionKey }).Distinct().LongCountAsync(cancellationToken).ConfigureAwait(false);
                return new OutboxStatistics(pending, dead, blocked);
            },
            cancellationToken);

    private Task<bool> FinishAsync(OutboxAttemptOutcome outcome, CancellationToken cancellationToken, Action<OutboxDelivery> apply)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return UseAsync(
            async c =>
            {
                var delivery = await c.Set<OutboxDelivery>().FirstOrDefaultAsync(d => d.Id == outcome.DeliveryId, cancellationToken).ConfigureAwait(false);
                if (delivery is null || delivery.Status != OutboxDeliveryStatus.InFlight
                    || !string.Equals(delivery.LeaseOwner, outcome.LeaseOwner, StringComparison.Ordinal))
                {
                    return false;
                }

                delivery.LeaseOwner = null;
                delivery.LeaseExpiresAtUtc = null;
                delivery.LastAttemptAtUtc = outcome.AttemptedAtUtc;
                delivery.LastError = outcome.Error;
                delivery.LastExecutionLogId = outcome.ExecutionLogId;
                apply(delivery);
                return (await SaveWinnersAsync(c, [delivery], cancellationToken).ConfigureAwait(false)).Count == 1;
            },
            cancellationToken);
    }

    /// <summary>Marks the given expanded messages completed when every delivery completed or was skipped.</summary>
    private static async Task<int> CompleteMessagesAsync(DbContext c, IQueryable<OutboxMessage> candidates, int maxCount, CancellationToken cancellationToken)
    {
        var deliveries = c.Set<OutboxDelivery>();
        var done = await candidates
            .Where(m => m.Status == OutboxMessageStatus.Expanded
                && !deliveries.Any(d => d.MessageId == m.Id && d.Status != OutboxDeliveryStatus.Completed
                    && d.Status != OutboxDeliveryStatus.Skipped && d.Status != OutboxDeliveryStatus.Discarded))
            .OrderBy(m => m.Sequence)
            .Take(maxCount)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (done.Count == 0)
        {
            return 0;
        }

        var ids = done.Select(m => m.Id).ToList();
        var finishedAt = (await deliveries.AsNoTracking().Where(d => ids.Contains(d.MessageId)).Select(d => new { d.MessageId, d.CompletedAtUtc })
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .GroupBy(d => d.MessageId)
            .ToDictionary(g => g.Key, g => g.Max(d => d.CompletedAtUtc));
        foreach (var message in done)
        {
            message.Status = OutboxMessageStatus.Completed;
            message.CompletedAtUtc = finishedAt.GetValueOrDefault(message.Id) ?? message.ExpandedAtUtc;
        }

        return (await SaveWinnersAsync(c, done, cancellationToken).ConfigureAwait(false)).Count;
    }

    /// <summary>
    /// Saves the tracked changes. Rows changed by someone else since they were read are dropped and the rest saved
    /// again; returns the entities whose change was written.
    /// </summary>
    private static async Task<List<T>> SaveWinnersAsync<T>(DbContext context, IReadOnlyList<T> entities, CancellationToken cancellationToken)
        where T : class
    {
        var lost = new HashSet<object>(ReferenceEqualityComparer.Instance);
        while (true)
        {
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return entities.Where(e => !lost.Contains(e)).ToList();
            }
            catch (DbUpdateConcurrencyException ex) when (ex.Entries.Count > 0)
            {
                foreach (var entry in ex.Entries)
                {
                    lost.Add(entry.Entity);
                    entry.State = EntityState.Detached;
                }
            }
        }
    }

    private async Task<T> UseAsync<T>(Func<TContext, Task<T>> action, CancellationToken cancellationToken)
    {
        var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            return await action(context).ConfigureAwait(false);
        }
    }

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
