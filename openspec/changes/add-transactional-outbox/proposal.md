# Proposal: Transactional Outbox for Durable Event Delivery

## Why

`add-dynamic-api-integration-library` dispatches events in-process. If the application crashes, restarts or is redeployed after the business transaction commits but before the third-party call finishes, the call is lost and nothing retries it. That is gap G-R1, the most serious reliability gap in the source plan. A failed call also cannot be retried hours later or replayed by an operator, and events about the same entity can reach the partner out of order.

**This change is required before 1.0.** Version `1.0.0` of the packages is not published until this change is implemented and archived (see `add-dynamic-api-integration-library` design D19). Until then, releases are `0.x` previews with a documented at-most-once delivery warning.

## What Changes

- Applications can **enqueue** an event into an outbox **as part of their own database transaction**, so the event is saved if and only if the business change is.
- A **background delivery worker** claims outbox messages using leases, so several application instances can run safely. It dispatches them through the existing trigger and execution pipeline.
- **Delivery is tracked per trigger**: an event that fans out to three subscriptions is tracked as three deliveries, and a failure in one does not re-send the others.
- **Durable retries with backoff** over hours (separate from the in-call Polly retries), then a **dead-letter** state, and an API to **requeue** dead-lettered deliveries.
- **At-least-once delivery with deterministic idempotency keys**, so partners can de-duplicate re-sends.
- **Ordering per partition key**: messages sharing a partition key (for example, an order id) are delivered in enqueue order.
- **Cleanup**: completed messages and their payloads are purged after a configurable retention period.
- A delivery seam, so a message broker transport can replace in-process dispatch later without changing the enqueue API.
- An EF Core implementation of the outbox store in the `DynamicApiIntegration.EntityFrameworkCore` package.

## Capabilities

### New Capabilities
- `durable-event-delivery`: Transactional enqueue, worker claiming and leasing, delivery tracking per trigger, durable retry and dead-letter, requeue, partition ordering, idempotency keys, cleanup, and outbox telemetry.

### Modified Capabilities
None. This change builds on `event-triggers` and `api-execution` from `add-dynamic-api-integration-library` without changing their requirements. That change must be archived first.

## Impact

- **Core:** new `IApiEventOutbox`, `IOutboxStore`, `IOutboxDeliveryPublisher`, a hosted worker (`OutboxDeliveryWorker`), options, and new models (`OutboxMessage`, `OutboxDelivery`).
- **EF package:** new `OutboxMessages` and `OutboxDeliveries` tables and indexes, registered by a separate opt-in call (`ApplyDynamicApiOutboxConfigurations`), so EF users who never use the outbox get no outbox tables in their migrations, and an EF outbox store that writes through the consumer's `DbContext`, so it joins the consumer's transaction.
- **Dependencies:** `Microsoft.Extensions.Hosting.Abstractions`, for the hosted worker.
- **Consumers:** use `IApiEventOutbox.EnqueueAsync` in place of `IApiEventDispatcher.PublishAsync` wherever delivery must survive crashes. Direct `PublishAsync` stays available for fire-and-forget calls.
