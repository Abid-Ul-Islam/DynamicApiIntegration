# Design

## Context

This change builds on `add-dynamic-api-integration-library`, specifically `IApiEventDispatcher`, `IApiExecutionEngine`, the idempotency key in `retry-resilience`, and the store and EF packages. For motivation, see proposal.md. For behavior, see `specs/durable-event-delivery`.

## Goals / Non-Goals

**Goals:** at-least-once delivery for each trigger that survives crashes, safe multi-instance workers, partition ordering, operator recovery.

**Non-Goals:** exactly-once delivery (impossible across an HTTP boundary; partners de-duplicate using the idempotency key), a message broker transport (only the seam is added), and an operator UI.

## Decisions

**D1 – A two-table model.** `OutboxMessages` (id as UUIDv7, event name, payload, partition key, sequence, tokens, idempotency key, mode override, cascade depth, trace context, status, timestamps) and `OutboxDeliveries` (id, message id, trigger id, subscription id, status `Pending|InFlight|Scheduled|Completed|Skipped|DeadLettered`, attempt count, next attempt time, lease owner, lease expiry, last error, last execution log id). *Alternative:* one table with a status per message. Rejected because partial fan-out failure would re-send deliveries that had already succeeded.

**D1b – Tenant:** `OutboxMessages.TenantId` is captured at enqueue time (explicit or from the accessor). The ordering key is `(TenantId, PartitionKey)`, and the index becomes `(TenantId, PartitionKey, Sequence)`.

**D2 – Fan-out is expanded once.** The first worker to claim a pending message evaluates its triggers (conditions and token mappings) and writes the delivery rows in one transaction. It then marks the message `Expanded`. Re-evaluating on every retry would make deliveries depend on configuration changed after the event.

**D3 – Claiming is an atomic conditional update.** The worker runs `UPDATE ... SET LeaseOwner=@me, LeaseExpiresAt=@t WHERE Id IN (candidates) AND (Status='Pending' OR (Status='InFlight' AND LeaseExpiresAt<@now) OR (Status='Scheduled' AND NextAttemptAt<=@now))`, then reads back the rows it owns. This is portable across SQL Server, PostgreSQL and SQLite, and needs neither `SKIP LOCKED` nor provider-specific hints. *Alternative:* `FOR UPDATE SKIP LOCKED`. Faster, but not portable. It can be added later as an optimization for a specific provider.

**D4 – Ordering by partition:** a candidate delivery is eligible only if no message with the same partition key and a lower `Sequence` has a delivery that is not finished (under the `Block` policy, `DeadLettered` counts as not finished). `Sequence` is a monotonic value from the store: an identity column in EF. The supporting index is on `(TenantId, PartitionKey, Sequence)`.

**D5 – Enqueue through the consumer's context.** The EF `IOutboxStore` adds the entity to the consumer's `DbContext` and does **not** call `SaveChanges`, so it joins the consumer's transaction. A non-EF store must take part in the caller's transaction in the same way. This is documented as a contract of the store.
- Enqueue uses the scoped `TContext` instance the application itself saves (its unit of work). Everything the worker does (claiming, expansion, completion, requeue, purge) uses short-lived contexts from `IDbContextFactory<TContext>`, like the configuration stores (main change D22), so worker activity never saves the application's pending changes. The consumer therefore registers the context both ways (`AddDbContextFactory` also registers the scoped context), and the startup check verifies both.

**D6 – Two retry layers, kept separate.** The in-execution retries from `retry-resilience` (a hand-written loop; main change D1) handle blips of a few seconds. The outbox schedule (default 30 s base, 1 h cap, 10 attempts, about 6 hours in total) handles outages. One outbox "attempt" equals one execution, which may itself contain several HTTP attempts.

**D7 – The delivery seam** is `IOutboxDeliveryPublisher.DeliverAsync(OutboxDelivery, ct)`. The default calls `IApiExecutionEngine` in-process. A broker transport would replace it with a publisher that sends to a queue, with a consumer on the other side calling the engine.

**D7b – Outbox schema is opt-in.** `ApplyDynamicApiIntegrationConfigurations(...)` does **not** map the outbox entities. Consumers who want the outbox also call `modelBuilder.ApplyDynamicApiOutboxConfigurations(this, schema, tablePrefix)` with the same schema and prefix; like the main mappings (main change D23), it takes the context to apply provider-specific rules. The standalone `DynamicApiDbContext` gets an `IncludeOutbox` option (default `false`). `AddDynamicApiOutbox()` with the EF store checks at startup that the outbox entities are in the model, and fails with a message naming the missing call. *Alternative:* always mapping the tables. Rejected because users who never use the outbox would get unused tables and migration noise.

**D7c – Concurrency on outbox rows** comes from the conditional-update claim (D3) and lease ownership, not from `ConcurrencyStamp`: outbox entities are not configuration and are not edited by admins, so the stamp interceptor does not apply to them.

**D8 – The worker** is a `BackgroundService`. It polls on a configurable interval (default 1 s, backing off to 10 s when idle), with a batch size (default 50) and a parallelism setting (default 4, using the endpoint concurrency limit from `retry-resilience`). The worker stops gracefully: it finishes in-flight deliveries, or lets their leases expire.

## Risks / Trade-offs

- [Polling load on the database] → Adaptive idle backoff. An index on `(Status, NextAttemptAt)`. An optional notification hint can come later.
- [The `Block` policy stalls a partition indefinitely] → A blocked-partition metric, and a documented alert. `Skip` is available.
- [Payloads containing personal data sit in the outbox] → Deleted after the retention period. Payloads are encrypted at rest only when the consumer's database encryption covers them. A Data Protection payload encryptor is a possible later addition.
- [Duplicate sends after a crash] → Deterministic idempotency keys. Partners that do not support idempotency may see duplicates, which is inherent to at-least-once delivery and documented.

## Migration Plan

This change is additive. Consumers opt in by calling `ApplyDynamicApiOutboxConfigurations(this, ...)` (or setting `IncludeOutbox` on the standalone context), adding the EF migration for the two new tables, and calling `AddDynamicApiOutbox()`. Users who don't opt in see no schema change. Existing `PublishAsync` callers are unaffected.
