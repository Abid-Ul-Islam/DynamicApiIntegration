# event-triggers Specification

## Purpose
Lets an application publish a named domain event with a payload, and have the configured triggers decide (without hardcoded routing) which subscriptions to execute, with which tokens and in what order.

## Requirements

### Requirement: Publish an event by name
The library SHALL accept a published event name and payload, find the active triggers for that event name, and return a dispatch result. The result SHALL list matched triggers, skipped triggers with the reason each was skipped (`ConditionNotMet`, `SubscriptionInactive` or `SubscriptionNotFound`), one execution result per executed subscription, and any errors from evaluating a trigger.

#### Scenario: Two triggers match
- **WHEN** `Order.Created` is published and two active triggers exist for it
- **THEN** both target subscriptions are executed, and the dispatch result has two execution results

#### Scenario: No triggers
- **WHEN** an event with no active triggers is published
- **THEN** the dispatch result is empty and successful, and no subscription is executed

### Requirement: One correlation id per publish
All executions started by one publish SHALL share one correlation id (the caller's, or one generated for the publish), and their logs SHALL record the event name as published, after normalization.

#### Scenario: Shared correlation id
- **WHEN** `order.created` is published and two triggers configured as `Order.Created` execute
- **THEN** both logs carry the same correlation id and the event name `order.created`

### Requirement: Event name matching
Event names SHALL be matched case-insensitively. Published names SHALL be normalized before lookup (default: trimmed), and the consumer MAY configure a different normalization.

#### Scenario: Case-insensitive match
- **WHEN** `order.created` is published and a trigger is configured for `Order.Created`
- **THEN** the trigger matches

### Requirement: Declarative conditions
A trigger with a condition expression SHALL run only if the event payload satisfies it. The condition SHALL be evaluated before the trigger's configuration is validated, so a malformed condition is reported as `TriggerEvaluation`. Conditions SHALL support field paths, the operators `eq`, `neq`, `in`, `notIn`, `gt`, `gte`, `lt`, `lte`, `contains` and `exists`, and nested `and`/`or` groups.

#### Scenario: Condition not satisfied
- **WHEN** a trigger has the condition `order.total gt 100` and the payload has `order.total = 50`
- **THEN** the trigger is skipped with reason `ConditionNotMet`

#### Scenario: Missing field
- **WHEN** a condition references `order.coupon` and the payload has no such field
- **THEN** the comparison evaluates to false (`exists` returns false) and no error is raised

### Requirement: Condition evaluation is bounded
Condition evaluation SHALL enforce limits on nesting depth (default 32) and on the number of nodes (default 256). A condition that exceeds a limit or is malformed SHALL produce a trigger-level error with category `TriggerEvaluation`.

#### Scenario: Malformed condition isolated
- **WHEN** one of three matching triggers has an invalid condition JSON
- **THEN** that trigger reports a `TriggerEvaluation` error, and the other two still execute

### Requirement: Payload-to-token mapping
A trigger's token mappings SHALL map token names to paths in the event payload. Mapped values SHALL be merged with the caller-supplied tokens according to the token precedence rules in `token-templating`. A mapping whose path is missing from the payload SHALL leave the token unset rather than fail the trigger. Mappings SHALL NOT set the built-in `TenantId` or `CorrelationId` tokens.

#### Scenario: Map nested field
- **WHEN** the mapping is `{"OrderId": "order.id"}` and the payload has `order.id = 42`
- **THEN** the subscription renders `{{OrderId}}` as `42`

#### Scenario: Payload cannot change the tenant
- **WHEN** a trigger maps `{"TenantId": "customer.tenant"}` and the event is published for tenant `acme` with `customer.tenant = globex`
- **THEN** `{{TenantId}}` renders as `acme`

### Requirement: Ordering and parallelism
Matching triggers SHALL be dispatched in ascending execution order. Triggers that share an order value and are all marked parallel MAY run concurrently, up to a configurable maximum degree of parallelism (default 4). All others SHALL run one after another.

#### Scenario: Order respected
- **WHEN** triggers with orders 2, 0 and 1 match
- **THEN** they are dispatched in the order 0, 1, 2

### Requirement: Per-trigger failure isolation
A failure in one trigger's evaluation or execution SHALL NOT prevent the remaining matching triggers from being dispatched.

#### Scenario: First execution fails
- **WHEN** the first of two triggers results in an HTTP 500 failure
- **THEN** the second trigger is still executed

### Requirement: Target subscription state still enforced
A trigger SHALL respect its target subscription's active flag and resolved execution mode. A trigger whose subscription is inactive SHALL be skipped with reason `SubscriptionInactive`. A trigger whose subscription does not exist or is not visible to the tenant SHALL be skipped with reason `SubscriptionNotFound`.

#### Scenario: Inactive target
- **WHEN** an active trigger targets an inactive subscription
- **THEN** the trigger is skipped with reason `SubscriptionInactive`

### Requirement: Trace linkage
Executions started by a trigger SHALL carry the trigger id and the event name into the execution log and the outcome contexts.

#### Scenario: Log identifies trigger
- **WHEN** a trigger for `Order.Created` executes its subscription
- **THEN** the execution log has that trigger id and event name `Order.Created`

### Requirement: Cascade depth limit
Events published from inside an outcome handler or a dispatch SHALL carry a cascade depth, tracked automatically for code running inside a dispatch and settable explicitly on the publish request (for deferred delivery such as the outbox). Dispatch SHALL refuse events whose depth exceeds a configurable limit (default 5), and SHALL record a `TriggerEvaluation` error.

#### Scenario: Recursive trigger loop
- **WHEN** an outcome handler for subscription A publishes an event that triggers subscription A again
- **THEN** dispatch stops once depth 5 is exceeded, and an error is recorded instead of recursing forever

### Requirement: Event payload size limit
Dispatch SHALL reject event payloads larger than a configurable maximum (default 1 MB), or that are not valid JSON, with a `TriggerEvaluation` error, without executing any subscription.

#### Scenario: Oversized payload
- **WHEN** a 5 MB payload is published with the default limit
- **THEN** no subscription executes, and the dispatch result reports the size violation
