# Design

## Context

This change builds on `add-dynamic-api-integration-library`, specifically `IApiEventDispatcher`, `IApiExecutionEngine`, the idempotency key in `retry-resilience`, and the store and EF packages. For motivation, see proposal.md. For behavior, see `specs/durable-event-delivery`.

## Goals / Non-Goals

**Goals:** at-least-once delivery for each trigger that survives crashes, safe multi-instance workers, partition ordering, operator recovery.

**Non-Goals:** exactly-once delivery (impossible across an HTTP boundary; partners de-duplicate using the idempotency key), a message broker transport (only the seam is added), and an operator UI.

## Decisions

**D1 – A two-table model.** `OutboxMessages` (id as UUIDv7, event name, payload, partition key, sequence, tokens, idempotency key, mode override, cascade depth, trace context, status, timestamps) and `OutboxDeliveries` (id, message id, trigger id, subscription id, status `Pending|InFlight|Scheduled|Completed|Skipped|DeadLettered`, attempt count, next attempt time, lease owner, lease expiry, last error, last execution log id). *Alternative:* one table with a status per message. Rejected because partial fan-out failure would re-send deliveries that had already succeeded.
- Implemented (milestone 14) as `OutboxMessage` and `OutboxDelivery` in `DynamicApiIntegration.Core.Outbox`. The message status is `Pending` (not yet expanded), `Expanded` or `Completed`. The message also stores the sensitive token names, the correlation id and the W3C `traceparent`/`tracestate` (for the span link), and `ExpandedAtUtc`/`CompletedAtUtc`. The delivery also stores the tokens mapped from the payload at expansion (`MappedTokensJson`, required by D2), `LastAttemptAtUtc`, `CreatedAtUtc` and `CompletedAtUtc`.
- A message becomes `Completed` when every delivery is `Completed` or `Skipped`; the store does this in the same write as the last completion. A message with a dead-lettered delivery stays `Expanded`, so cleanup keeps it.

**D1b – Tenant:** `OutboxMessages.TenantId` is captured at enqueue time (explicit or from the accessor). The ordering key is `(TenantId, PartitionKey)`, and the index becomes `(TenantId, PartitionKey, Sequence)`.

**D2 – Fan-out is expanded once.** The first worker to claim a pending message evaluates its triggers (conditions and token mappings) and writes the delivery rows in one transaction. It then marks the message `Expanded`. Re-evaluating on every retry would make deliveries depend on configuration changed after the event.
- Messages are not leased. `IOutboxStore.ExpandAsync` writes the deliveries only if the message is still `Pending` and returns `false` otherwise, so when two workers expand the same message both may evaluate the triggers (which has no side effects), but only one writes. A message with no deliveries goes straight to `Completed`.

**D3 – Claiming is an atomic conditional update.** The worker runs `UPDATE ... SET LeaseOwner=@me, LeaseExpiresAt=@t WHERE Id IN (candidates) AND (Status='Pending' OR (Status='InFlight' AND LeaseExpiresAt<@now) OR (Status='Scheduled' AND NextAttemptAt<=@now))`, then reads back the rows it owns. This is portable across SQL Server, PostgreSQL and SQLite, and needs neither `SKIP LOCKED` nor provider-specific hints. *Alternative:* `FOR UPDATE SKIP LOCKED`. Faster, but not portable. It can be added later as an optimization for a specific provider.
- The attempt count goes up when a delivery is claimed, not when its outcome is recorded, so a delivery that keeps crashing its worker still reaches the maximum number of attempts.
- Recording an outcome (`CompleteAsync`, `ScheduleAsync`, `DeadLetterAsync`) is also conditional: it applies only while the delivery is `InFlight` under the caller's lease owner, and returns `false` otherwise. A worker whose lease expired and was taken over by another worker cannot overwrite the new attempt. A lease that expired but was not yet reclaimed can still be completed by its owner.

**D4 – Ordering by partition:** a candidate delivery is eligible only if no message with the same partition key and a lower `Sequence` has a delivery that is not finished (under the `Block` policy, `DeadLettered` counts as not finished). `Sequence` is a monotonic value from the store: an identity column in EF. The supporting index is on `(TenantId, PartitionKey, Sequence)`.
- An earlier message that has not been expanded yet also holds the partition, because it may still produce deliveries. Partition keys and tenant ids are compared exactly (ordinal).

**D5 – Enqueue through the consumer's context.** The EF `IOutboxStore` adds the entity to the consumer's `DbContext` and does **not** call `SaveChanges`, so it joins the consumer's transaction. A non-EF store must take part in the caller's transaction in the same way. This is documented as a contract of the store.
- Enqueue uses the scoped `TContext` instance the application itself saves (its unit of work). Everything the worker does (claiming, expansion, completion, requeue, purge) uses short-lived contexts from `IDbContextFactory<TContext>`, like the configuration stores (main change D22), so worker activity never saves the application's pending changes. The consumer therefore registers the context both ways (`AddDbContextFactory` also registers the scoped context), and the startup check verifies both.

**D6 – Two retry layers, kept separate.** The in-execution retries from `retry-resilience` (a hand-written loop; main change D1) handle blips of a few seconds. The outbox schedule (default 30 s base, 1 h cap, 10 attempts, so 9 delays totalling about 3 hours before jitter) handles outages. One outbox "attempt" equals one execution, which may itself contain several HTTP attempts.

**D7 – The delivery seam** is `IOutboxDeliveryPublisher.DeliverAsync(OutboxDeliveryContext, ct)`, where the context carries the delivery, its message and the delivery's idempotency key, and the result is an `ExecutionResult` that the worker classifies. The default calls `IApiExecutionEngine` in-process. A broker transport would replace it with a publisher that sends to a queue, with a consumer on the other side calling the engine.

**D7b – Outbox schema is opt-in.** `ApplyDynamicApiIntegrationConfigurations(...)` does **not** map the outbox entities. Consumers who want the outbox also call `modelBuilder.ApplyDynamicApiOutboxConfigurations(this, schema, tablePrefix)` with the same schema and prefix; like the main mappings (main change D23), it takes the context to apply provider-specific rules. The standalone `DynamicApiDbContext` gets an `IncludeOutbox` option (default `false`), set with `optionsBuilder.IncludeDynamicApiOutbox()` (see D13). `AddDynamicApiOutbox()` with the EF store checks at startup that the outbox entities are in the model, and fails with a message naming the missing call. *Alternative:* always mapping the tables. Rejected because users who never use the outbox would get unused tables and migration noise.

**D7c – Concurrency on outbox rows** comes from the conditional-update claim (D3) and lease ownership, not from `ConcurrencyStamp`: outbox entities are not configuration and are not edited by admins, so the stamp interceptor does not apply to them.

**D8 – The worker** is a `BackgroundService`. It polls on a configurable interval (default 1 s, backing off to 10 s when idle), with a batch size (default 50) and a parallelism setting (default 4, using the endpoint concurrency limit from `retry-resilience`). The worker stops gracefully: it finishes in-flight deliveries, or lets their leases expire.

**D9 – Store contract (milestone 14).** `IOutboxStore` has `EnqueueAsync` (joins the caller's unit of work, assigns `Sequence`), `GetPendingMessagesAsync`, `ExpandAsync`, `ClaimAsync`, `CompleteAsync` (with a `skipped` flag), `ScheduleAsync`, `DeadLetterAsync`, `RequeueAsync` and `PurgeAsync`. Every method except enqueue takes the current time from its arguments, so the worker's `TimeProvider` controls it. The requeue filter's time range applies to the delivery's last attempt time. The shared contract suite is `OutboxStoreContractTests` in `tests/DynamicApiIntegration.Testing`; `InMemoryOutboxStore` (test support only, not shipped) passes it, and the EF store must pass it in milestone 18. Option defaults are in `OutboxOptions`, including a cleanup interval (default 1 hour) that the spec does not fix.

**D10 – Enqueue (milestone 15).** `ApiEventOutbox.EnqueueAsync` validates the whole event before it calls the store, and throws `OutboxValidationException` (a `DynamicApiException`) synchronously, before returning a task, so nothing is written and the caller's unit of work is untouched. It checks:
- the event name, normalized with `EventDispatchOptions.NormalizeEventName` (required, at most 200 characters, matching the trigger column);
- the payload against `EventDispatchOptions.MaxPayloadBytes` (the same limit as direct dispatch), and that it is valid JSON, so a bad payload is rejected at enqueue instead of being dead-lettered later;
- the tenant id format (category `Configuration`);
- the partition key and idempotency key (non-blank, at most 200 characters) and the correlation id (at most 128, matching the log column), none with control characters;
- the cascade depth against `MaxCascadeDepth`;
- that the caller tokens serialize to JSON (category `TokenResolution`).

Other failures use category `TriggerEvaluation`, the same as direct dispatch. Enqueue also captures:
- the tenant: the explicit one, otherwise the accessor's;
- the cascade depth: the running dispatch's depth + 1, or 0 outside a dispatch;
- the W3C `traceparent`/`tracestate` of `Activity.Current`;
- a correlation id, generated when the caller gives none, so every delivery and retry shares it;
- a UUIDv7 id and `EnqueuedAtUtc` from the injected `TimeProvider`.

Tokens are stored as a JSON object. At delivery their values are `JsonElement`s, which the token formatter already handles.

**D11 – Delivery worker (milestone 16).**

*Hosting and scopes*
- `OutboxDeliveryWorker` (a `BackgroundService`) opens one DI scope per poll.
- From that scope it resolves `IOutboxStore`, `IOutboxDeliveryPublisher`, `ITriggerStore` and `ISubscriptionStore`, plus the condition evaluator and `DynamicApiIntegrationOptions` (event and validation settings) when they are registered.
- An internal `OutboxDeliveryProcessor` runs the poll. Attempts within one poll share the scope, as dispatcher triggers already do.
- The lease owner is `{machine}/{process id}/{guid}`, one per worker instance.

*Claiming*
- A poll expands up to `BatchSize` pending messages.
- It then claims deliveries in rounds of at most `MaxDegreeOfParallelism`, up to `BatchSize` attempts per poll.
- Claiming one round at a time, rather than a whole batch, keeps deliveries that are only waiting their turn from using up their lease. This refines D8, where the batch size bounded claims directly.

*Polling, failures and shutdown*
- Polling waits `PollingInterval` after a poll that found work. While idle, the wait doubles up to `MaxIdlePollingInterval`.
- A failed poll (for example, the database is down) is logged and backed off. It never stops the worker.
- On stop the worker claims nothing new and lets attempts in progress finish.
- If the host's shutdown timeout runs out first, those attempts are cancelled without recording an outcome, so their leases expire and they are retried.
- Outcomes are recorded with `CancellationToken.None`, so a finished attempt is not repeated because of a shutdown.

*Expansion*
- Expansion uses the same internal `TriggerMatcher` as direct dispatch, extracted from `ApiEventDispatcher`.
- A trigger whose condition is not met, or whose subscription is missing or inactive, gets no delivery.
- A trigger whose condition, token mappings or configuration cannot be evaluated gets a delivery that is dead-lettered at once with `RequiresEvaluation = true` and the error. The other triggers are unaffected.
- When such a delivery is requeued, the worker evaluates the trigger as it is then. It skips the delivery if the condition no longer holds or the trigger is gone, dead-letters it again if evaluation still fails, and otherwise delivers with the freshly mapped tokens.
- This adds `OutboxDelivery.RequiresEvaluation` to D1.

*Classification*
- Success completes the delivery. A result in mode `Off` completes it as `Skipped`. `Shadow` counts as completed.
- Retryable failures are scheduled while attempts remain. Retryable means `Timeout`, `CircuitOpen`, `Throttled`, `UnhandledException`, or `HttpError` with 408, 429, 5xx or no response (a connection failure).
- Every other failure is dead-lettered.
- A publisher that throws counts as `UnhandledException`.
- The recorded error is `{Category} (HTTP {status}): {message}`, truncated to 2000 characters.

*Retry delay*
- The delay is `RetryBaseDelay × 2^(attempt − 1)`, capped at `RetryMaxDelay`, then varied by ±20 % and capped again.

*Idempotency key*
- The key is `{caller key}:{trigger id}`, or `{message id}:{trigger id}` when the caller gave none, with ids as 32-digit hex (`OutboxIdempotencyKey.For`).

*Tenant and cascade depth*
- `EngineOutboxDeliveryPublisher` executes with the message's tenant, tokens, sensitive token names, mode override and correlation id, and the tokens mapped at expansion.
- While it runs, `TenantIds.Resolve` uses the message's tenant (even null) as the ambient tenant in place of the accessor's. The execution, and any events its outcome handlers publish, never pick up the worker's ambient context.
- The running cascade depth is the message's depth.

*Tokens*
- Caller tokens reach the execution as JSON values. A `DateTimeOffset`, for example, arrives as a JSON string, so a format specifier applies as it does to mapped payload tokens.

*Not yet*
- Log event ids are 6001–6010. Outbox metrics and the span link come in milestone 17 (task 4.2).

**D12 – Operations and telemetry (milestone 17).**

*Operator API*
- `IOutboxOperations` (default `OutboxOperations`) is the operator API.
- `RequeueAsync(OutboxRequeueFilter)` rejects a reversed time range or an empty id list, so an empty list can never be mistaken for "everything". It logs the count and adds it to `dynamic_api.outbox.requeued`.
- `PurgeExpiredAsync()` deletes messages completed more than `Retention` ago, in batches of `CleanupBatchSize` (default 500), until a batch comes back short. It adds the total to `dynamic_api.outbox.purged`.
- `GetStatisticsAsync()` returns the backlog.

*Cleanup worker*
- `OutboxCleanupWorker` (a `BackgroundService`) runs the purge once at start, then every `CleanupInterval`.
- A failed run is logged and retried at the next interval.
- It is safe on several instances, because purging is an idempotent delete.

*Statistics*
- `IOutboxStore` gains `GetStatisticsAsync(policy)`, returning `OutboxStatistics`:
  - pending messages: not yet expanded, or with a pending, in-flight or scheduled delivery;
  - dead-lettered deliveries;
  - blocked partitions: distinct tenant and partition-key pairs holding a dead letter, counted under `Block` only.
- The delivery worker reads the statistics at most every `StatisticsInterval` (default 30 s), so the gauges cost one query per interval rather than per poll.
- It publishes them to observable gauges: `dynamic_api.outbox.pending`, `dynamic_api.outbox.dead_lettered` and `dynamic_api.outbox.blocked_partitions`.
- The gauges report the last values read in this process, and nothing until a worker has run.

*Counters and histograms*
- `dynamic_api.outbox.attempts`, tagged with the event and `dynamic_api.outbox.outcome` (`completed`, `skipped`, `scheduled` or `dead_lettered`).
- `dynamic_api.outbox.dead_letters`, which also counts deliveries dead-lettered at expansion.
- `dynamic_api.outbox.delivery.lag`, in seconds from enqueue to the completion or skip of each delivery.
- Tenant tags follow `EventDispatchOptions.IncludeTenantInMetrics`.
- An outcome ignored because the lease was lost is not counted.

*Delivery span*
- Each attempt gets a `dynamic_api.outbox.deliver` span (kind `Consumer`) tagged with the event, tenant, attempt number and outcome.
- The span is marked as an error when the attempt fails, or when it is abandoned on shutdown.
- It *links* to the enqueuing span, parsed from the stored `traceparent`/`tracestate`, rather than being its child: delivery happens later, possibly in another process, and may be retried many times.
- The execution span `dynamic_api.execute` is a child of the delivery span.

*Discard (added after milestone 19)*
- `IOutboxOperations.DiscardAsync(filter)` gives up on matching dead letters. It takes the same filter and checks as requeue, adds the count to `dynamic_api.outbox.discarded`, and logs a warning.
- `IOutboxStore.DiscardAsync(filter, nowUtc)` sets the new delivery status `Discarded` and the finish time, and keeps the last error, so the audit trail shows an operator gave up rather than a condition skipping the call.
- A discarded delivery counts as finished: it no longer holds its partition, and its message completes once every delivery is completed, skipped or discarded. Cleanup then deletes the message.

**D13 – EF Core store (milestone 18).**

*Schema*
- `ApplyDynamicApiOutboxConfigurations(this, schema, tablePrefix)` maps `OutboxMessages` and `OutboxDeliveries`.
- `Sequence` is the message table's identity **primary key**, and `Id` is a unique alternate key that deliveries reference (cascade delete). SQLite generates values only for an integer primary key, so a non-key identity column would not work there.
- Indexes: deliveries on `(Status, NextAttemptAtUtc)` and `MessageId`; messages on `(TenantId, PartitionKey, Sequence)` and `(Status, Sequence)`.
- Partition keys are compared exactly, like tenant ids (a binary collation on SQL Server). Event names ignore case, like the trigger column.
- The standalone context's option is the options-builder call `IncludeDynamicApiOutbox()`. It registers an EF options extension, so contexts with and without it get separate EF service providers and separate cached models. No `DbSet` properties are added, because EF would map them even without the opt-in.

*Store*
- The store is `EntityFrameworkOutboxStore<TContext>`, named like `EntityFrameworkIntegrationStore<TContext>` rather than `EfOutboxStore` as the task called it.
- Its constructor takes `IDbContextFactory<TContext>` and the application's scoped `TContext`. Enqueue adds to the scoped context and throws a clear error when there is none.
- `AddDynamicApiEntityFrameworkStores<TContext>()` also registers it as the `IOutboxStore`.
- State changes are conditional updates through EF concurrency tokens: delivery status, attempt count and lease owner, plus the message status for expansion. They are not set-based `ExecuteUpdate` statements, because the package compiles against EF Core 8 and that API is not binary-compatible with EF Core 10. A row another worker changed first is dropped and the rest are saved.
- A claim that lost rows tries the next candidates, for up to 5 rounds, so contention does not leave deliveries waiting for the next poll.
- A message completes in a second step after its last delivery's outcome commits. Whichever worker commits last sees every delivery finished. Purge first completes messages left `Expanded` by a crash between the two steps.

*Registration and start-up*
- `AddDynamicApiOutbox(configure)` is added now, so the start-up check can be tested. It registers `OutboxOptions`, `IApiEventOutbox`, the engine publisher, `IOutboxOperations` and both workers, and a second call has no effect. Milestone 19 adds its documentation.
- With the outbox enabled, the EF start-up check fails when the outbox entities are missing from the model. The message names `IncludeDynamicApiOutbox()` for the standalone context, or `ApplyDynamicApiOutboxConfigurations(this)` for your own context.
- It also fails when no scoped context is registered (D5).

*Verified*
- The contract suite, a rollback test and a two-worker test pass on SQLite (a file database, one connection per context).
- The SQL Server run uses Testcontainers and is skipped where Docker is unavailable, as it is on the development machine.

**D14 – Integration (milestone 19).** `AddDynamicApiOutbox()` (added in milestone 18, D13) is the registration. The README section "Durable delivery with the outbox" covers when to use the outbox instead of `PublishAsync`, at-least-once delivery and idempotency keys, retries, partition ordering and the dead-letter policy, requeue and cleanup, and which metrics to alert on. The end-to-end test runs real hosts on one SQLite database file:
- it enqueues one event in a committed transaction and one in a rolled-back transaction;
- it stops before any delivery, as a crash would;
- after a restart it checks that each trigger's partner received the committed event once, and the event was retried once after a 503, with the same idempotency key on both attempts;
- a further restart sends nothing.

The README's at-most-once preview warning stays until this change is archived (see the workflow follow-up in tasks.md).

## Risks / Trade-offs

- [Polling load on the database] → Adaptive idle backoff. An index on `(Status, NextAttemptAt)`. An optional notification hint can come later.
- [The `Block` policy stalls a partition indefinitely] → A blocked-partition metric, and a documented alert. `Skip` is available.
- [Payloads containing personal data sit in the outbox] → Deleted after the retention period. Payloads are encrypted at rest only when the consumer's database encryption covers them. A Data Protection payload encryptor is a possible later addition.
- [Identity order is not commit order] → An identity `Sequence` is assigned at insert, so of two concurrent transactions enqueuing for the same partition, the later-numbered one can commit first and be delivered before the other is visible. Writes to the same entity normally conflict in the application's own transaction, which serializes them; consumers that need strict ordering across independent transactions must serialize those transactions themselves. Documented in the README in milestone 19.
- [Duplicate sends after a crash] → Deterministic idempotency keys. Partners that do not support idempotency may see duplicates, which is inherent to at-least-once delivery and documented.

## Migration Plan

This change is additive. Consumers opt in by calling `ApplyDynamicApiOutboxConfigurations(this, ...)` (or setting `IncludeOutbox` on the standalone context), adding the EF migration for the two new tables, and calling `AddDynamicApiOutbox()`. Users who don't opt in see no schema change. Existing `PublishAsync` callers are unaffected.
