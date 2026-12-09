# outcome-hooks Specification

## Purpose
Lets consumer code react to the success or failure of a specific integration call through named handlers, without those handlers ever affecting the outcome of the call itself.

## Requirements

### Requirement: Unified handler with success and failure callbacks
A handler SHALL declare a key, and SHALL be able to implement a success callback, a failure callback, or both. A callback that is not implemented SHALL do nothing.

#### Scenario: Success-only handler
- **WHEN** a handler implements only the success callback and the call fails
- **THEN** nothing happens for that handler, and no error is raised

### Requirement: Handler key resolution
Handlers SHALL be matched case-insensitively. The first rule that has at least one registered handler wins: (1) the subscription's outcome handler key; (2) the subscription name; (3) `{EndpointName}:{SubscriptionName}`; (4) the global fallback key `*`, when the fallback is enabled (disabled by default).

#### Scenario: Explicit key shared by two subscriptions
- **WHEN** two subscriptions both have outcome handler key `PaymentSettled`
- **THEN** the handler registered under `PaymentSettled` runs for both

#### Scenario: Composite key disambiguates
- **WHEN** endpoints `A` and `B` both have a subscription `Sync`, and a handler is registered under `B:Sync` only
- **THEN** that handler runs for `B`'s `Sync` and not for `A`'s

#### Scenario: No handler
- **WHEN** no handler matches any rule
- **THEN** the execution completes normally with no error

### Requirement: When handlers run
Handlers SHALL run inside the execution call, after the outcome is known and before the execution log is written, so that hook errors are stored in the same record. Contexts SHALL carry the id of that log record. Handlers SHALL run for configuration failures once the endpoint and subscription are known, and SHALL NOT run when either cannot be found. They SHALL NOT run in `Off` mode, nor in `Shadow` mode unless the subscription enables it.

#### Scenario: Inactive subscription
- **WHEN** an inactive subscription with a registered handler is executed in `Live` mode
- **THEN** the failure callback runs with error category `Configuration`

#### Scenario: Caller cancels during hooks
- **WHEN** the caller cancels while the first of two handlers is running
- **THEN** the handler that did not run is recorded as a hook error rather than skipped silently

### Requirement: Outcome contexts
The success context SHALL carry: the endpoint, subscription, trigger id and event name, correlation id, mode, status code, response headers, response body, resolved tokens, duration and execution log id. The failure context SHALL carry the same fields, plus the exception, attempt count and whether the failure was transient. Values of sensitive tokens and secrets SHALL be redacted in both.

#### Scenario: Failure context contents
- **WHEN** a call fails after 3 attempts with status 503
- **THEN** the failure context has attempt count 3, status 503 and transient = true

### Requirement: Multiple handlers per key in deterministic order
Several handlers MAY be registered under one key. They SHALL run one after another, by their declared order and then by registration order.

#### Scenario: Two handlers
- **WHEN** handlers with order 2 and order 1 are registered under the same key
- **THEN** the order-1 handler runs first

### Requirement: Handler exceptions isolated
An exception thrown by a handler SHALL NOT change the execution result and SHALL NOT stop other handlers from running. It SHALL be logged and recorded in the execution log's hook-error field.

#### Scenario: Handler throws
- **WHEN** the first of two handlers throws during the success callback
- **THEN** the second handler still runs, the result remains a success, and the log records the hook error

### Requirement: Handlers run in their own DI scope
Each dispatch of handlers SHALL resolve scoped and transient handlers from a fresh dependency-injection scope created for that dispatch.

#### Scenario: Scoped DbContext in handler
- **WHEN** a handler depends on a scoped database context and runs from a background trigger
- **THEN** it receives a valid scope that is disposed after the handler completes

### Requirement: Handler time limit
Handler execution SHALL be bounded by a configurable timeout (default 30 s). A handler that exceeds the timeout SHALL be cancelled through its cancellation token and recorded as a hook error.

#### Scenario: Slow handler
- **WHEN** a handler runs longer than the timeout
- **THEN** its token is cancelled, a hook error is recorded, and the execution result is returned
