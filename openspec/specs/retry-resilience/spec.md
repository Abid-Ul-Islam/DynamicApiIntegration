# retry-resilience Specification

## Purpose
Makes outbound calls resilient to transient failures (retries, backoff, rate-limit hints, circuit breaking and a bounded overall budget) without duplicating side effects at the third party.

## Requirements

### Requirement: Retry on configured conditions
A failed attempt SHALL be retried, up to the subscription's maximum retry count, when it failed with a network exception (retried by default), a per-attempt timeout (not retried by default, because the server may already have processed the request), or a status code in the subscription's retry status codes (default `408,429,500,502,503,504`).

#### Scenario: Transient 503 then success
- **WHEN** the first attempt returns 503, the second returns 200, and the max retry count is 3
- **THEN** the result succeeds with attempt count 2

#### Scenario: Non-retryable status
- **WHEN** an attempt returns 400
- **THEN** no retry is made, and the result fails with attempt count 1

### Requirement: Safe retry defaults for non-idempotent methods
The default maximum retry count SHALL be 3 for GET, HEAD, PUT and DELETE, and 0 for POST and PATCH. POST and PATCH SHALL be retried only when retries are configured explicitly **and** an idempotency key is configured.

#### Scenario: POST without idempotency key
- **WHEN** a POST subscription has max retry count 3 and no idempotency key
- **THEN** validation reports a configuration warning, and at run time no retries are made

### Requirement: Stable idempotency key per logical execution
When a subscription enables idempotency, the library SHALL send an idempotency header (default name `Idempotency-Key`). Its value SHALL be the caller-supplied key, or else one generated per logical execution, and SHALL be identical on every retry attempt.

#### Scenario: Same key across retries
- **WHEN** a POST with idempotency enabled is retried twice
- **THEN** all three attempts carry the same `Idempotency-Key` value

### Requirement: Backoff strategies with jitter
Delays between attempts SHALL follow the configured strategy (`Constant`, `Linear` or `Exponential`, default `Exponential`) from the base delay (default 500 ms). Jitter SHALL be applied when enabled (the default).

#### Scenario: Exponential without jitter
- **WHEN** the base delay is 500 ms, the strategy is exponential and jitter is off
- **THEN** the delays before attempts 2, 3 and 4 are 500, 1000 and 2000 ms

### Requirement: Retry-After honored with a cap
For 429 and 503 responses with a `Retry-After` header (delta-seconds or HTTP-date), the next delay SHALL be the header value, capped at a configurable maximum (default 60 s). If the header value exceeds the cap, the execution SHALL stop retrying and return the failure.

#### Scenario: Retry-After within cap
- **WHEN** a 429 response has `Retry-After: 2`
- **THEN** the next attempt starts no earlier than 2 seconds later

#### Scenario: Retry-After over cap
- **WHEN** a 503 response has `Retry-After: 3600` and the cap is 60 s
- **THEN** no further retry is made, and the result fails with status 503

### Requirement: Overall execution budget
Each execution SHALL have a total time budget covering all attempts and delays, configurable (default: the attempt timeout × (max retries + 1), at most 5 minutes). No attempt or delay SHALL start once it would exceed the budget.

#### Scenario: Budget exhausted
- **WHEN** the remaining budget is smaller than the next backoff delay
- **THEN** retries stop, and the result fails with error category `Timeout`

#### Scenario: Retry wait overruns the budget
- **WHEN** the wait before a retry takes longer than planned and ends after the budget has run out
- **THEN** no further attempt starts, and the result fails with error category `Timeout` and keeps the last attempt's outcome

### Requirement: Success-condition failures are not retried
A response whose status is successful but whose body fails the subscription's success condition SHALL NOT be retried.

#### Scenario: 200 with error body
- **WHEN** an attempt returns 200 and the body fails the success condition
- **THEN** the result fails with attempt count 1

### Requirement: Circuit breaker per endpoint
The library SHALL track the failure ratio per endpoint over a sampling window. When the ratio passes a configurable threshold, it SHALL open the circuit for a break duration (defaults: 50% failures over at least 10 calls in 30 s, open for 30 s; the settings apply to all endpoints). While the circuit is open, executions SHALL fail fast with error category `CircuitOpen` and send nothing.

#### Scenario: Circuit opens
- **WHEN** the endpoint's failure ratio exceeds the threshold within the window
- **THEN** further executions fail immediately with `CircuitOpen` until the break duration ends

#### Scenario: Half-open probe
- **WHEN** the break duration has ended
- **THEN** one trial request is allowed while other calls still fail with `CircuitOpen`, and its success closes the circuit

### Requirement: What the circuit breaker counts
Only network errors, timeouts and status codes 408, 429 and 5xx SHALL count as circuit-breaker failures. Every attempt, including retries, SHALL pass through the circuit breaker, so a circuit that opens during retries stops them.

#### Scenario: Client errors do not open the circuit
- **WHEN** an endpoint returns only 400 responses
- **THEN** the circuit stays closed

#### Scenario: Circuit opens mid-retry
- **WHEN** the circuit opens while an execution is waiting to retry
- **THEN** the next attempt fails with `CircuitOpen` and nothing more is sent

### Requirement: Concurrency limit per endpoint
The library SHALL support an optional maximum number of concurrent in-flight requests per endpoint (off by default; when on, 10 in flight and no queue unless configured). Executions beyond the limit SHALL wait in a bounded queue, or else fail with error category `Throttled`.

#### Scenario: Limit reached
- **WHEN** the limit is 2, 2 requests are in flight and the queue is full
- **THEN** a new execution fails with `Throttled` and sends nothing
