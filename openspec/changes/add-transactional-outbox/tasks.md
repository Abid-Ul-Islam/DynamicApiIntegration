# Tasks

Prerequisite: `add-dynamic-api-integration-library` is implemented.

Milestones: each numbered section below is one milestone, continuing the numbering of `add-dynamic-api-integration-library` (milestones 1–13). Section 1 is milestone 14, section 2 is milestone 15, and so on to section 6, milestone 19.

## 1. Models and contracts

- [x] 1.1 Add the `OutboxMessage` and `OutboxDelivery` models, the status enums, `IApiEventOutbox`, `IOutboxStore` (enqueue, claim, expand, complete, schedule, dead-letter, requeue, purge) and `IOutboxDeliveryPublisher`; verify that they compile and that unit tests cover the default option values
- [x] 1.2 Implement an in-memory `IOutboxStore` and a reusable store contract test suite (claiming, lease expiry, partition eligibility); verify that the suite passes against the in-memory store

## 2. Enqueue

- [x] 2.1 Implement `ApiEventOutbox.EnqueueAsync` (validation, partition key, idempotency key, trace context and cascade depth capture, no network I/O); verify the oversized-payload and empty-name tests

## 3. Delivery worker

- [x] 3.1 Implement fan-out expansion (evaluate triggers once and write the delivery rows); verify the no-matching-triggers and partial-failure scenarios
- [x] 3.2 Implement `OutboxDeliveryWorker` (polling with idle backoff, claiming, parallelism, graceful shutdown) and the default in-process publisher; verify with a test that stops the worker mid-delivery and checks that the lease expires and the delivery is reclaimed
- [x] 3.3 Implement outcome classification, the durable retry schedule, dead-lettering and deterministic idempotency keys; verify the 503-then-recover, 400-dead-lettered-immediately and same-key-after-restart tests with WireMock and a fake `TimeProvider`
- [x] 3.4 Implement partition ordering with the `Block` and `Skip` policies; verify the update-waits-for-create, block and skip tests
- [x] 3.5 Resolve the execution mode at delivery time; verify that an endpoint switched to `Off` completes the delivery as skipped with no HTTP call
- [x] 3.6 Capture the tenant at enqueue and use it for expansion, delivery and requeue, with partition ordering scoped by tenant; verify the no-ambient-tenant and same-partition-key-in-two-tenants scenarios

## 4. Operations

- [ ] 4.1 Implement the requeue API (by id and by filter) and the cleanup job; verify that requeue resets the attempt count, keeps the idempotency key, and that cleanup deletes only completed messages past retention
- [ ] 4.2 Add the outbox metrics and the span linked to the enqueue trace; verify with `MeterListener` and `ActivityListener` tests

## 5. EF Core store

- [ ] 5.1 Add the `OutboxMessages` and `OutboxDeliveries` entity configurations (identity `Sequence`, indexes on `(Status, NextAttemptAt)` and `(TenantId, PartitionKey, Sequence)`), registered only by `ApplyDynamicApiOutboxConfigurations(this, schema, tablePrefix)` and by the standalone context's `IncludeOutbox` option; verify that a migration generated with the opt-in contains the tables and indexes, and that one generated without it contains no outbox tables
- [ ] 5.2 Implement `EfOutboxStore` (enqueue through the application's scoped context without `SaveChanges`; worker operations through `IDbContextFactory`; an atomic conditional-update claim); verify the store contract suite against SQLite and SQL Server (Testcontainers), including the transaction-rollback test and a two-worker no-double-claim test
- [ ] 5.3 Make `AddDynamicApiOutbox()` with the EF store fail at startup with a clear message when the outbox entities are not in the model; verify with a host test that leaves out the opt-in call

## 6. Integration and docs

- [ ] 6.1 Add `AddDynamicApiOutbox()` registration and a README section (when to use the outbox instead of `PublishAsync`, at-least-once semantics, partition ordering, alerting on dead letters and blocked partitions); verify with an end-to-end test that enqueues inside an EF transaction, restarts the host, and checks that the partner received exactly one request per trigger with stable idempotency keys

## Workflow follow-up

- Archiving this change lifts the 1.0 release gate (D19 in `add-dynamic-api-integration-library`). After archive, remove the at-most-once warning from the README and release notes.

- Archive this change after `add-dynamic-api-integration-library` has been archived.
