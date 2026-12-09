# durable-event-delivery Specification

## Purpose
Guarantees that events recorded alongside a business change are eventually delivered to their configured third-party subscriptions, even across crashes and restarts. Delivery is ordered per partition, retried durably, and dead-lettered when it cannot succeed.

## Requirements

### Requirement: Transactional enqueue
The library SHALL provide an enqueue operation that accepts an event name, a payload, and optional partition key, caller tokens, idempotency key and execution mode override. It SHALL write the message through the consumer's unit of work, so that the message is saved only if the consumer's transaction commits.

#### Scenario: Transaction rolled back
- **WHEN** a consumer enqueues `Order.Created` inside a transaction that then rolls back
- **THEN** no outbox message exists, and no third-party call is ever made

#### Scenario: Transaction committed
- **WHEN** the transaction commits
- **THEN** exactly one pending outbox message exists for that event

### Requirement: Enqueue validation
Enqueue SHALL reject, synchronously and before writing anything, a payload larger than the event payload size limit, a payload that is not valid JSON, an empty event name, an invalid tenant id, a partition key, idempotency key or correlation id that is blank, too long or contains control characters, caller tokens that cannot be serialized, and an event enqueued beyond the maximum cascade depth. It SHALL NOT perform any network I/O.

#### Scenario: Empty event name rejected at enqueue
- **WHEN** an event with an empty or blank name is enqueued
- **THEN** enqueue throws a validation exception, and nothing is written

#### Scenario: Oversized payload rejected at enqueue
- **WHEN** a payload larger than the limit is enqueued
- **THEN** enqueue throws a validation exception, and nothing is written

### Requirement: Delivery survives process failure
Pending messages SHALL be delivered by a background worker after the process restarts. A message claimed by a worker that stops without completing it SHALL become claimable again after its lease expires (default lease 2 minutes).

#### Scenario: Crash after commit
- **WHEN** the process stops after the transaction commits and before any delivery attempt
- **THEN** after restart the worker delivers the message

#### Scenario: Crash mid-delivery
- **WHEN** a worker claims a delivery and stops before recording the outcome
- **THEN** once the lease expires, another worker claims and attempts the delivery again

### Requirement: Safe concurrent workers
When several workers run against the same store, each pending delivery SHALL be claimed by at most one worker at a time. An outcome reported by a worker whose lease has been taken over by another worker SHALL be ignored.

#### Scenario: Two instances
- **WHEN** two application instances run workers against the same database
- **THEN** no delivery is attempted by both instances concurrently

### Requirement: Delivery tracked per trigger
When a message is first processed, the matching triggers SHALL be resolved and recorded as one delivery per trigger. Each delivery SHALL be retried, completed or dead-lettered independently. Trigger configuration changes made after this point SHALL NOT change the set of deliveries.

#### Scenario: Partial failure
- **WHEN** `Order.Created` matches triggers A and B, A succeeds and B fails
- **THEN** only B is retried, and A is not sent again

#### Scenario: No matching triggers
- **WHEN** a message matches no active triggers
- **THEN** the message is marked completed with zero deliveries

### Requirement: Trigger evaluation failure isolated
A trigger whose condition or token mappings cannot be evaluated when a message is expanded SHALL get a delivery that is dead-lettered at once with the error, without affecting the other triggers. When that delivery is requeued, the trigger SHALL be evaluated as it is at that time.

#### Scenario: Trigger cannot be evaluated
- **WHEN** `Order.Created` matches triggers A and B, and B's token mappings are invalid
- **THEN** A is delivered, B's delivery is dead-lettered with the error, and after B is fixed and requeued it is delivered

### Requirement: Deterministic idempotency key
Each delivery SHALL pass an idempotency key to execution. It SHALL be the caller-supplied key combined with the trigger id, or else a value derived from the message id and trigger id. The key SHALL be identical on every attempt of that delivery, including attempts after a restart.

#### Scenario: Re-delivery after crash
- **WHEN** a delivery is attempted, the worker crashes, and the delivery is attempted again
- **THEN** both HTTP requests carry the same idempotency key

### Requirement: Durable retry with backoff
A delivery that fails with a retryable outcome SHALL be scheduled for another attempt using exponential backoff with jitter (default base 30 s, maximum delay 1 h), up to a maximum number of attempts (default 10). Retryable outcomes are the error categories `Timeout`, `CircuitOpen`, `Throttled` and `UnhandledException`, and `HttpError` with status 408, 429 or 5xx, or with no response at all (a connection failure). A delivery publisher that throws counts as `UnhandledException`.

#### Scenario: Partner down for an hour
- **WHEN** the partner returns 503 for 40 minutes and then recovers
- **THEN** the delivery succeeds on a later scheduled attempt without operator action

### Requirement: Dead-letter
A delivery SHALL be moved to the dead-letter state when it reaches the maximum number of attempts, or immediately when it fails with a non-retryable outcome (`Configuration`, `TokenResolution`, `Authentication`, `TriggerEvaluation`, or another 4xx status). The last error and the execution log id SHALL be recorded.

#### Scenario: Bad request is dead-lettered immediately
- **WHEN** a delivery fails with status 400
- **THEN** it is dead-lettered after one attempt, with the error recorded

### Requirement: Requeue dead-lettered deliveries
The library SHALL provide an operation to requeue dead-lettered deliveries by id, or by filter (event name, subscription, and a time range on the last attempt). It SHALL reset the attempt count and keep the same idempotency key.

#### Scenario: Operator fixes config and requeues
- **WHEN** an operator fixes a subscription's credentials and requeues its dead-lettered deliveries
- **THEN** they are attempted again and succeed

### Requirement: Ordering per partition key
Messages with the same partition key SHALL be delivered in enqueue order. A delivery SHALL NOT start while an earlier message with the same partition key has not been expanded into deliveries yet, or still has deliveries that are pending, in flight or scheduled for retry. Messages without a partition key have no ordering guarantee.

#### Scenario: Update waits for create
- **WHEN** `Order.Created` and `Order.Updated` are enqueued with partition key `order-42`, and the create delivery is scheduled for retry
- **THEN** the update is not delivered until the create delivery completes or is dead-lettered

### Requirement: Dead-letter policy for ordered partitions
A configurable policy SHALL decide what happens to a partition after a dead-letter: `Block` (default) holds later messages until the dead-letter is requeued and completed, or discarded by an operator; `Skip` lets later messages proceed.

#### Scenario: Block holds the partition
- **WHEN** the policy is `Block` and a delivery for `order-42` is dead-lettered
- **THEN** later `order-42` messages stay pending, and the blocked-partition metric is above zero

#### Scenario: Skip releases the partition
- **WHEN** the policy is `Skip` and a delivery for `order-42` is dead-lettered
- **THEN** later `order-42` messages are delivered

#### Scenario: Operator discards a dead letter
- **WHEN** the policy is `Block`, a delivery for `order-42` is dead-lettered, and an operator discards it
- **THEN** the delivery is never sent, its last error is kept, later `order-42` messages are delivered, and its message completes once its other deliveries have finished

### Requirement: Execution mode evaluated at delivery time
The execution mode SHALL be resolved when a delivery is attempted, not when the message is enqueued. A delivery that resolves to `Off` SHALL complete as skipped.

#### Scenario: Endpoint switched to Off before delivery
- **WHEN** a message is enqueued while the endpoint is `Live`, and the endpoint is switched to `Off` before delivery
- **THEN** the delivery completes as skipped, and no HTTP call is made

### Requirement: Cleanup of completed messages
Completed messages and their deliveries SHALL be deleted after a configurable retention period (default 7 days), by a cleanup process that runs at a configurable interval (default 1 hour). Dead-lettered messages SHALL be kept until they are requeued and completed, or discarded by an operator.

#### Scenario: Retention elapsed
- **WHEN** a completed message is older than the retention period
- **THEN** the cleanup process deletes it and its payload

### Requirement: Tenant preserved through the outbox
An enqueued message SHALL record the tenant id resolved at enqueue time. Fan-out, delivery and requeue SHALL use that tenant's scope, never the worker's ambient context. Partition ordering SHALL be scoped to tenant and partition key together.

#### Scenario: Worker has no ambient tenant
- **WHEN** an event is enqueued for tenant `acme` and later delivered by a background worker with no HTTP context
- **THEN** only Acme's triggers are expanded and executed

#### Scenario: Same partition key in two tenants
- **WHEN** Acme and Globex both enqueue messages with partition key `order-1`, and Acme's delivery is blocked
- **THEN** Globex's message is still delivered

### Requirement: Outbox storage schema is opt-in
Persistent outbox storage SHALL be added to a consumer's schema only when the consumer opts in. Consumers who do not use the outbox SHALL get no outbox tables. Turning the outbox on without its storage SHALL fail at startup with a message that names the missing step.

#### Scenario: Library used without outbox
- **WHEN** an EF Core consumer applies the library's configuration and does not opt in to the outbox
- **THEN** the generated migration contains no outbox tables

#### Scenario: Outbox enabled without schema
- **WHEN** the consumer enables the outbox with the EF store but has not opted in to the outbox schema
- **THEN** application startup fails with an error naming the missing opt-in call

#### Scenario: Library used with outbox
- **WHEN** an EF Core consumer opts in to the outbox schema
- **THEN** the generated migration contains the message and delivery tables with their claim and partition indexes

### Requirement: Outbox telemetry
The library SHALL emit metrics for pending message count, delivery lag (enqueue to completion), attempts (by outcome), dead-letter count and blocked partition count, and SHALL link the delivery span to the trace that enqueued the message. A failed attempt SHALL mark its delivery span as an error.

#### Scenario: Dead letter counted
- **WHEN** a delivery is dead-lettered
- **THEN** the dead-letter counter goes up, the attempt is counted with outcome `dead_lettered`, and the dead-lettered gauge reports it

#### Scenario: Trace continuity
- **WHEN** a request handler enqueues an event and the worker later delivers it
- **THEN** the delivery span is linked to the original request's trace

### Requirement: Sensitive tokens encrypted at rest
The values of caller tokens marked sensitive SHALL be stored in the outbox only in encrypted form, bound to the message's tenant, and decrypted when the delivery is attempted. Enqueuing a non-null sensitive token SHALL be rejected when no encryption is available. A delivery whose sensitive token cannot be decrypted SHALL fail with error category `TokenResolution` without calling the partner.

#### Scenario: Sensitive token stored encrypted
- **WHEN** an event is enqueued with token `Note` = `rush` marked sensitive
- **THEN** the stored message does not contain `rush`, and the delivery sends `rush` to the partner

#### Scenario: No encryption available
- **WHEN** an event with a sensitive token is enqueued and Data Protection is not registered
- **THEN** enqueue fails with error category `Configuration` and nothing is stored

#### Scenario: Token cannot be decrypted
- **WHEN** a worker with a different key ring attempts a delivery with a sensitive token
- **THEN** the delivery is dead-lettered with error category `TokenResolution` and nothing is sent

### Requirement: Tokens render as in a direct call
A caller token SHALL render the same text in a delivery from the outbox as it would in a direct execution, with or without a format specifier, for strings, numbers, booleans, enums, Guids, TimeSpans, dates and times.

#### Scenario: Enum and formatted Guid
- **WHEN** an event carries token `Mode` = `ExecutionMode.Shadow` and token `Id`, a Guid rendered as `{{Id:N}}`
- **THEN** the delivery renders `Shadow` and the 32-digit Guid, as a direct call does

### Requirement: Outbox settings validated at start-up
Start-up SHALL fail, naming each setting, when an outbox setting is out of range or when the lease is not longer than one execution can take (the execution budget plus the outcome handler timeout plus 30 seconds), so that a delivery still running is never claimed and sent by another worker. The default lease SHALL be 10 minutes.

#### Scenario: Lease shorter than an execution
- **WHEN** the lease is 2 minutes and the maximum execution budget is 5 minutes
- **THEN** start-up fails naming `Outbox.LeaseDuration`

#### Scenario: Zero polling interval
- **WHEN** the outbox polling interval is zero
- **THEN** start-up fails naming `Outbox.PollingInterval`

### Requirement: Expansion claimed by one worker
A worker SHALL claim a pending message, for a lease, before resolving its triggers. Other workers SHALL NOT expand a message while its claim holds. When the claim expires before the message is expanded, another worker SHALL be able to claim it.

#### Scenario: Concurrent claims
- **WHEN** four workers claim pending messages at the same time and one message is pending
- **THEN** exactly one worker receives the message

#### Scenario: Claiming worker stops
- **WHEN** the worker that claimed a message stops before expanding it
- **THEN** another worker claims the message once the lease has expired
