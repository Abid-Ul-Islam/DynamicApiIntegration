using DynamicApiIntegration.Core.Abstractions.Stores;
using DynamicApiIntegration.Core.Outbox;

namespace DynamicApiIntegration.Testing;

/// <summary>Every message and delivery in an outbox store.</summary>
/// <param name="Messages">The messages.</param>
/// <param name="Deliveries">The deliveries.</param>
public sealed record OutboxSnapshot(IReadOnlyList<OutboxMessage> Messages, IReadOnlyList<OutboxDelivery> Deliveries)
{
    /// <summary>Gets a delivery by id.</summary>
    public OutboxDelivery Delivery(Guid id) => Deliveries.Single(d => d.Id == id);

    /// <summary>Gets a message by id.</summary>
    public OutboxMessage Message(Guid id) => Messages.Single(m => m.Id == id);
}

/// <summary>
/// Behavior every <see cref="IOutboxStore"/> must have (spec: durable-event-delivery): expansion, claiming, leases,
/// outcomes, partition ordering, requeue and purge. Derive once per implementation.
/// </summary>
public abstract class OutboxStoreContractTests
{
    /// <summary>The start time used by the tests.</summary>
    protected static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    /// <summary>Creates an empty store.</summary>
    protected abstract Task<IOutboxStore> CreateStoreAsync();

    /// <summary>Reads every message and delivery.</summary>
    protected abstract Task<OutboxSnapshot> ReadAsync(IOutboxStore store);

    /// <summary>Enqueues a message and commits it. Stores with a unit of work override this to save.</summary>
    protected virtual Task EnqueueAndCommitAsync(IOutboxStore store, OutboxMessage message) => store.EnqueueAsync(message);

    // ----- Builders ---------------------------------------------------------------------------------------

    /// <summary>Creates a pending message.</summary>
    public static OutboxMessage Message(string eventName = "Order.Created", string? partitionKey = null, string? tenant = null) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenant,
        EventName = eventName,
        Payload = """{"id":42}""",
        PartitionKey = partitionKey,
        EnqueuedAtUtc = T0,
    };

    /// <summary>Creates a pending delivery of a message.</summary>
    public static OutboxDelivery Delivery(OutboxMessage message, Guid? subscriptionId = null) => new()
    {
        Id = Guid.NewGuid(),
        MessageId = message.Id,
        TriggerId = Guid.NewGuid(),
        SubscriptionId = subscriptionId ?? Guid.NewGuid(),
        CreatedAtUtc = T0,
    };

    private static OutboxClaimRequest Claim(string owner, DateTimeOffset now, int max = 50, OutboxDeadLetterPolicy policy = OutboxDeadLetterPolicy.Block) =>
        new() { Owner = owner, NowUtc = now, LeaseDuration = Lease, MaxCount = max, DeadLetterPolicy = policy };

    private static OutboxAttemptOutcome Outcome(Guid deliveryId, string owner, DateTimeOffset at, string? error = null) =>
        new(deliveryId, owner, at) { Error = error, ExecutionLogId = Guid.NewGuid() };

    /// <summary>Enqueues a message, commits it and expands it into the given number of deliveries.</summary>
    private async Task<(OutboxMessage Message, OutboxDelivery[] Deliveries)> SeedAsync(IOutboxStore store, OutboxMessage message, int deliveries = 1)
    {
        await EnqueueAndCommitAsync(store, message);
        var rows = Enumerable.Range(0, deliveries).Select(_ => Delivery(message)).ToArray();
        Assert.True(await store.ExpandAsync(message.Id, rows, T0));
        return (message, rows);
    }

    private static async Task<Guid[]> ClaimIdsAsync(IOutboxStore store, OutboxClaimRequest request) =>
        (await store.ClaimAsync(request)).Select(c => c.Delivery.Id).ToArray();

    // ----- Enqueue and expansion ----------------------------------------------------------------------------

    [SkippableFact]
    public async Task Enqueued_messages_are_pending_in_sequence_order()
    {
        var store = await CreateStoreAsync();
        var first = Message();
        var second = Message();
        await EnqueueAndCommitAsync(store, first);
        await EnqueueAndCommitAsync(store, second);

        Assert.Equal([first.Id], (await store.ClaimPendingMessagesAsync(1, T0, Lease)).Select(m => m.Id));
        var pending = await store.ClaimPendingMessagesAsync(10, T0, Lease);

        Assert.Equal([second.Id], pending.Select(m => m.Id));
        Assert.Equal(OutboxMessageStatus.Pending, pending[0].Status);
        Assert.Equal(T0 + Lease, pending[0].ExpansionLeaseExpiresAtUtc);
    }

    [SkippableFact]
    public async Task Claimed_message_is_skipped_by_other_workers_until_its_lease_expires()
    {
        var store = await CreateStoreAsync();
        var message = Message();
        await EnqueueAndCommitAsync(store, message);

        var claims = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => store.ClaimPendingMessagesAsync(10, T0, Lease)));

        Assert.Equal(1, claims.Sum(c => c.Count));
        Assert.Empty(await store.ClaimPendingMessagesAsync(10, T0 + Lease - TimeSpan.FromSeconds(1), Lease));
        Assert.Equal([message.Id], (await store.ClaimPendingMessagesAsync(10, T0 + Lease, Lease)).Select(m => m.Id)); // the claimer crashed
    }

    [SkippableFact]
    public async Task Message_is_expanded_only_once()
    {
        var store = await CreateStoreAsync();
        var (message, deliveries) = await SeedAsync(store, Message(), deliveries: 2);

        Assert.False(await store.ExpandAsync(message.Id, [Delivery(message)], T0));

        var snapshot = await ReadAsync(store);
        Assert.Equal(OutboxMessageStatus.Expanded, snapshot.Message(message.Id).Status);
        Assert.Equal(T0, snapshot.Message(message.Id).ExpandedAtUtc);
        Assert.Equal(deliveries.Select(d => d.Id).Order(), snapshot.Deliveries.Select(d => d.Id).Order());
        Assert.Empty(await store.ClaimPendingMessagesAsync(10, T0, Lease));
    }

    [SkippableFact]
    public async Task Message_with_no_deliveries_completes_on_expansion()
    {
        var store = await CreateStoreAsync();
        var (message, _) = await SeedAsync(store, Message(), deliveries: 0);

        var stored = (await ReadAsync(store)).Message(message.Id);
        Assert.Equal(OutboxMessageStatus.Completed, stored.Status);
        Assert.Equal(T0, stored.CompletedAtUtc);
    }

    [SkippableFact]
    public async Task Expanding_an_unknown_message_writes_nothing()
    {
        var store = await CreateStoreAsync();
        var ghost = Message();

        Assert.False(await store.ExpandAsync(ghost.Id, [Delivery(ghost)], T0));
        Assert.Empty((await ReadAsync(store)).Deliveries);
    }

    // ----- Claiming and leases ------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Claim_leases_the_delivery_and_counts_the_attempt()
    {
        var store = await CreateStoreAsync();
        var (message, deliveries) = await SeedAsync(store, Message());

        var claimed = Assert.Single(await store.ClaimAsync(Claim("w1", T0)));

        Assert.Equal(deliveries[0].Id, claimed.Delivery.Id);
        Assert.Equal(message.Id, claimed.Message.Id);
        Assert.Equal(message.Payload, claimed.Message.Payload);
        Assert.Equal(OutboxDeliveryStatus.InFlight, claimed.Delivery.Status);
        Assert.Equal("w1", claimed.Delivery.LeaseOwner);
        Assert.Equal(T0 + Lease, claimed.Delivery.LeaseExpiresAtUtc);
        Assert.Equal(1, claimed.Delivery.AttemptCount);
        Assert.Empty(await store.ClaimAsync(Claim("w2", T0 + Lease)));
    }

    [SkippableFact]
    public async Task Claim_takes_at_most_the_requested_count_oldest_first()
    {
        var store = await CreateStoreAsync();
        var (_, first) = await SeedAsync(store, Message());
        var (_, second) = await SeedAsync(store, Message());
        await SeedAsync(store, Message());

        Assert.Equal([first[0].Id, second[0].Id], await ClaimIdsAsync(store, Claim("w1", T0, max: 2)));
        Assert.Single(await store.ClaimAsync(Claim("w2", T0, max: 2)));
    }

    [SkippableFact]
    public async Task Expired_lease_is_reclaimed_and_the_stale_owner_cannot_record_an_outcome()
    {
        var store = await CreateStoreAsync();
        var (_, deliveries) = await SeedAsync(store, Message());
        var id = deliveries[0].Id;
        await store.ClaimAsync(Claim("w1", T0));

        var reclaimed = Assert.Single(await store.ClaimAsync(Claim("w2", T0 + Lease + TimeSpan.FromSeconds(1))));
        Assert.Equal("w2", reclaimed.Delivery.LeaseOwner);
        Assert.Equal(2, reclaimed.Delivery.AttemptCount);

        Assert.False(await store.CompleteAsync(Outcome(id, "w1", T0)));
        Assert.False(await store.ScheduleAsync(Outcome(id, "w1", T0), T0));
        Assert.False(await store.DeadLetterAsync(Outcome(id, "w1", T0)));
        Assert.Equal(OutboxDeliveryStatus.InFlight, (await ReadAsync(store)).Delivery(id).Status);

        Assert.True(await store.CompleteAsync(Outcome(id, "w2", T0)));
    }

    [SkippableFact]
    public async Task Concurrent_claims_never_hand_out_a_delivery_twice()
    {
        var store = await CreateStoreAsync();
        for (var i = 0; i < 20; i++)
        {
            await SeedAsync(store, Message(), deliveries: 2);
        }

        var claims = await Task.WhenAll(Enumerable.Range(0, 8).Select(w => Task.Run(() => ClaimIdsAsync(store, Claim($"w{w}", T0, max: 7)))));

        var all = claims.SelectMany(c => c).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Equal(40, all.Count);
    }

    // ----- Outcomes -----------------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Scheduled_delivery_is_claimable_only_from_its_next_attempt_time()
    {
        var store = await CreateStoreAsync();
        var (_, deliveries) = await SeedAsync(store, Message());
        var id = deliveries[0].Id;
        await store.ClaimAsync(Claim("w1", T0));
        var next = T0.AddSeconds(30);

        Assert.True(await store.ScheduleAsync(Outcome(id, "w1", T0, "HTTP 503"), next));

        var stored = (await ReadAsync(store)).Delivery(id);
        Assert.Equal(OutboxDeliveryStatus.Scheduled, stored.Status);
        Assert.Equal(next, stored.NextAttemptAtUtc);
        Assert.Equal("HTTP 503", stored.LastError);
        Assert.NotNull(stored.LastExecutionLogId);
        Assert.Null(stored.LeaseOwner);
        Assert.Empty(await store.ClaimAsync(Claim("w1", next.AddTicks(-1))));
        Assert.Equal(2, Assert.Single(await store.ClaimAsync(Claim("w1", next))).Delivery.AttemptCount);
    }

    [SkippableFact]
    public async Task Message_completes_when_every_delivery_completed_or_was_skipped()
    {
        var store = await CreateStoreAsync();
        var (message, deliveries) = await SeedAsync(store, Message(), deliveries: 2);
        await store.ClaimAsync(Claim("w1", T0));
        var done = T0.AddSeconds(5);

        Assert.True(await store.CompleteAsync(Outcome(deliveries[0].Id, "w1", done)));
        Assert.Equal(OutboxMessageStatus.Expanded, (await ReadAsync(store)).Message(message.Id).Status);

        Assert.True(await store.CompleteAsync(Outcome(deliveries[1].Id, "w1", done), skipped: true));

        var snapshot = await ReadAsync(store);
        Assert.Equal(OutboxDeliveryStatus.Completed, snapshot.Delivery(deliveries[0].Id).Status);
        Assert.Equal(OutboxDeliveryStatus.Skipped, snapshot.Delivery(deliveries[1].Id).Status);
        Assert.Equal(done, snapshot.Delivery(deliveries[0].Id).CompletedAtUtc);
        Assert.Equal(OutboxMessageStatus.Completed, snapshot.Message(message.Id).Status);
        Assert.Equal(done, snapshot.Message(message.Id).CompletedAtUtc);
        Assert.False(await store.CompleteAsync(Outcome(deliveries[0].Id, "w1", done)));
    }

    [SkippableFact]
    public async Task Dead_letter_keeps_the_message_open_and_records_the_error()
    {
        var store = await CreateStoreAsync();
        var (message, deliveries) = await SeedAsync(store, Message());
        await store.ClaimAsync(Claim("w1", T0));

        Assert.True(await store.DeadLetterAsync(Outcome(deliveries[0].Id, "w1", T0, "HTTP 400")));

        var snapshot = await ReadAsync(store);
        Assert.Equal(OutboxDeliveryStatus.DeadLettered, snapshot.Delivery(deliveries[0].Id).Status);
        Assert.Equal("HTTP 400", snapshot.Delivery(deliveries[0].Id).LastError);
        Assert.Equal(OutboxMessageStatus.Expanded, snapshot.Message(message.Id).Status);
        Assert.Empty(await store.ClaimAsync(Claim("w1", T0.AddDays(1))));
    }

    // ----- Partition ordering -------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Later_message_in_a_partition_waits_until_earlier_deliveries_finish()
    {
        var store = await CreateStoreAsync();
        var (_, create) = await SeedAsync(store, Message("Order.Created", "order-42"));
        var (_, update) = await SeedAsync(store, Message("Order.Updated", "order-42"));

        Assert.Equal([create[0].Id], await ClaimIdsAsync(store, Claim("w1", T0)));
        Assert.Empty(await store.ClaimAsync(Claim("w1", T0)));

        await store.ScheduleAsync(Outcome(create[0].Id, "w1", T0, "HTTP 503"), T0.AddMinutes(1));
        Assert.Empty(await store.ClaimAsync(Claim("w1", T0.AddSeconds(30))));

        Assert.Equal([create[0].Id], await ClaimIdsAsync(store, Claim("w1", T0.AddMinutes(1))));
        await store.CompleteAsync(Outcome(create[0].Id, "w1", T0.AddMinutes(1)));
        Assert.Equal([update[0].Id], await ClaimIdsAsync(store, Claim("w1", T0.AddMinutes(1))));
    }

    [SkippableFact]
    public async Task Unexpanded_earlier_message_holds_its_partition()
    {
        var store = await CreateStoreAsync();
        var create = Message("Order.Created", "order-42");
        await EnqueueAndCommitAsync(store, create);
        var (_, update) = await SeedAsync(store, Message("Order.Updated", "order-42"));

        Assert.Empty(await store.ClaimAsync(Claim("w1", T0)));

        await store.ExpandAsync(create.Id, [], T0);
        Assert.Equal([update[0].Id], await ClaimIdsAsync(store, Claim("w1", T0)));
    }

    [SkippableFact]
    public async Task Messages_without_a_partition_key_or_in_other_partitions_are_not_held()
    {
        var store = await CreateStoreAsync();
        await SeedAsync(store, Message(partitionKey: "order-1"));
        var (_, unkeyed) = await SeedAsync(store, Message());
        var (_, other) = await SeedAsync(store, Message(partitionKey: "order-2"));
        await store.ClaimAsync(Claim("w1", T0, max: 1));

        Assert.Equal([unkeyed[0].Id, other[0].Id], await ClaimIdsAsync(store, Claim("w2", T0)));
    }

    [SkippableFact]
    public async Task Partition_is_scoped_by_tenant()
    {
        var store = await CreateStoreAsync();
        var (_, acme) = await SeedAsync(store, Message(partitionKey: "order-1", tenant: "acme"));
        var (_, globex) = await SeedAsync(store, Message(partitionKey: "order-1", tenant: "globex"));
        await SeedAsync(store, Message(partitionKey: "order-1", tenant: "acme"));
        await store.ClaimAsync(Claim("w1", T0, max: 1));
        await store.DeadLetterAsync(Outcome(acme[0].Id, "w1", T0, "HTTP 400"));

        Assert.Equal([globex[0].Id], await ClaimIdsAsync(store, Claim("w1", T0)));
    }

    [SkippableTheory]
    [InlineData(OutboxDeadLetterPolicy.Block)]
    [InlineData(OutboxDeadLetterPolicy.Skip)]
    public async Task Dead_letter_holds_the_partition_only_under_block(OutboxDeadLetterPolicy policy)
    {
        var store = await CreateStoreAsync();
        var (_, create) = await SeedAsync(store, Message("Order.Created", "order-42"));
        var (_, update) = await SeedAsync(store, Message("Order.Updated", "order-42"));
        await store.ClaimAsync(Claim("w1", T0, policy: policy));
        await store.DeadLetterAsync(Outcome(create[0].Id, "w1", T0, "HTTP 400"));

        var claimed = await ClaimIdsAsync(store, Claim("w1", T0, policy: policy));

        Guid[] expected = policy == OutboxDeadLetterPolicy.Skip ? [update[0].Id] : [];
        Assert.Equal(expected, claimed);
    }

    // ----- Requeue and purge --------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Requeue_by_id_resets_the_attempt_count_and_only_touches_dead_letters()
    {
        var store = await CreateStoreAsync();
        var (message, deliveries) = await SeedAsync(store, Message(), deliveries: 2);
        await store.ClaimAsync(Claim("w1", T0));
        await store.DeadLetterAsync(Outcome(deliveries[0].Id, "w1", T0, "HTTP 401"));

        Assert.Equal(1, await store.RequeueAsync(OutboxRequeueFilter.ForIds(deliveries[0].Id, deliveries[1].Id)));

        var snapshot = await ReadAsync(store);
        var requeued = snapshot.Delivery(deliveries[0].Id);
        Assert.Equal(OutboxDeliveryStatus.Pending, requeued.Status);
        Assert.Equal(0, requeued.AttemptCount);
        Assert.Equal(OutboxDeliveryStatus.InFlight, snapshot.Delivery(deliveries[1].Id).Status);
        Assert.Equal(message.IdempotencyKey, snapshot.Message(message.Id).IdempotencyKey);
        Assert.Equal(deliveries[0].Id, Assert.Single(await store.ClaimAsync(Claim("w1", T0))).Delivery.Id);
    }

    [SkippableFact]
    public async Task Requeue_by_filter_matches_event_subscription_and_time()
    {
        var store = await CreateStoreAsync();
        var subscription = Guid.NewGuid();
        var created = Message("Order.Created");
        var updated = Message("Order.Updated");
        await EnqueueAndCommitAsync(store, created);
        await EnqueueAndCommitAsync(store, updated);
        var match = Delivery(created, subscription);
        var otherSubscription = Delivery(created);
        var otherEvent = Delivery(updated, subscription);
        var late = Delivery(created, subscription);
        await store.ExpandAsync(created.Id, [match, otherSubscription, late], T0);
        await store.ExpandAsync(updated.Id, [otherEvent], T0);
        await store.ClaimAsync(Claim("w1", T0));
        foreach (var d in new[] { match, otherSubscription, otherEvent })
        {
            await store.DeadLetterAsync(Outcome(d.Id, "w1", T0.AddMinutes(5)));
        }

        await store.DeadLetterAsync(Outcome(late.Id, "w1", T0.AddHours(2)));

        var count = await store.RequeueAsync(new OutboxRequeueFilter
        {
            EventName = "order.created",
            SubscriptionId = subscription,
            FromUtc = T0,
            ToUtc = T0.AddHours(1),
        });

        Assert.Equal(1, count);
        var pending = (await ReadAsync(store)).Deliveries.Where(d => d.Status == OutboxDeliveryStatus.Pending).Select(d => d.Id);
        Assert.Equal([match.Id], pending);
    }

    [SkippableFact]
    public async Task Discard_finishes_dead_letters_releases_the_partition_and_completes_the_message()
    {
        var store = await CreateStoreAsync();
        var (create, createDeliveries) = await SeedAsync(store, Message("Order.Created", "order-42"), deliveries: 2);
        var (_, update) = await SeedAsync(store, Message("Order.Updated", "order-42"));
        await store.ClaimAsync(Claim("w1", T0));
        await store.DeadLetterAsync(Outcome(createDeliveries[0].Id, "w1", T0, "HTTP 400"));
        await store.CompleteAsync(Outcome(createDeliveries[1].Id, "w1", T0));
        Assert.Empty(await store.ClaimAsync(Claim("w1", T0)));
        var discardedAt = T0.AddHours(1);

        Assert.Equal(1, await store.DiscardAsync(OutboxRequeueFilter.ForIds(createDeliveries[0].Id, update[0].Id), discardedAt));

        var snapshot = await ReadAsync(store);
        var discarded = snapshot.Delivery(createDeliveries[0].Id);
        Assert.Equal(OutboxDeliveryStatus.Discarded, discarded.Status);
        Assert.Equal("HTTP 400", discarded.LastError);
        Assert.Equal(discardedAt, discarded.CompletedAtUtc);
        Assert.Equal(OutboxMessageStatus.Completed, snapshot.Message(create.Id).Status);
        Assert.Equal(OutboxDeliveryStatus.Pending, snapshot.Delivery(update[0].Id).Status);
        Assert.Equal(0, await store.RequeueAsync(OutboxRequeueFilter.ForIds(createDeliveries[0].Id)));
        Assert.Equal([update[0].Id], await ClaimIdsAsync(store, Claim("w1", discardedAt)));
        Assert.Equal(new OutboxStatistics(1, 0, 0), await store.GetStatisticsAsync(OutboxDeadLetterPolicy.Block));
        Assert.Equal(1, await store.PurgeAsync(discardedAt.AddSeconds(1), maxCount: 100));
    }

    [SkippableFact]
    public async Task Purge_deletes_only_messages_completed_before_the_cutoff()
    {
        var store = await CreateStoreAsync();
        var (old, oldDeliveries) = await SeedAsync(store, Message());
        var (recent, recentDeliveries) = await SeedAsync(store, Message());
        var (open, _) = await SeedAsync(store, Message());
        await store.ClaimAsync(Claim("w1", T0, max: 2));
        await store.CompleteAsync(Outcome(oldDeliveries[0].Id, "w1", T0));
        await store.CompleteAsync(Outcome(recentDeliveries[0].Id, "w1", T0.AddDays(8)));

        Assert.Equal(1, await store.PurgeAsync(T0.AddDays(7), maxCount: 100));

        var snapshot = await ReadAsync(store);
        Assert.Equal([recent.Id, open.Id], snapshot.Messages.Select(m => m.Id));
        Assert.DoesNotContain(snapshot.Deliveries, d => d.MessageId == old.Id);
        Assert.Equal(0, await store.PurgeAsync(T0.AddDays(7), maxCount: 100));
    }

    [SkippableFact]
    public async Task Purge_honors_the_batch_size()
    {
        var store = await CreateStoreAsync();
        for (var i = 0; i < 3; i++)
        {
            await SeedAsync(store, Message(), deliveries: 0);
        }

        Assert.Equal(2, await store.PurgeAsync(T0.AddDays(1), maxCount: 2));
        Assert.Equal(1, await store.PurgeAsync(T0.AddDays(1), maxCount: 2));
    }

    // ----- Statistics ----------------------------------------------------------------------------------------

    [SkippableFact]
    public async Task Statistics_count_the_backlog_dead_letters_and_blocked_partitions()
    {
        var store = await CreateStoreAsync();
        await EnqueueAndCommitAsync(store, Message());
        await SeedAsync(store, Message(), deliveries: 2);
        var (_, dead) = await SeedAsync(store, Message(partitionKey: "order-1", tenant: "acme"));
        await SeedAsync(store, Message(partitionKey: "order-1", tenant: "acme"));
        await SeedAsync(store, Message(partitionKey: "order-1", tenant: "acme"));
        var (_, done) = await SeedAsync(store, Message());
        await store.ClaimAsync(Claim("w1", T0));
        await store.DeadLetterAsync(Outcome(dead[0].Id, "w1", T0, "HTTP 400"));
        await store.CompleteAsync(Outcome(done[0].Id, "w1", T0));

        var block = await store.GetStatisticsAsync(OutboxDeadLetterPolicy.Block);
        var skip = await store.GetStatisticsAsync(OutboxDeadLetterPolicy.Skip);

        Assert.Equal(new OutboxStatistics(PendingMessages: 4, DeadLetteredDeliveries: 1, BlockedPartitions: 1), block);
        Assert.Equal(0, skip.BlockedPartitions);
        Assert.Equal(new OutboxStatistics(0, 0, 0), await (await CreateStoreAsync()).GetStatisticsAsync(OutboxDeadLetterPolicy.Block));
    }
}
