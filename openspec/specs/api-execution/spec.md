# api-execution Specification

## Purpose
Defines how one subscription is executed into a single outbound HTTP call: how the URL and body are built, timeouts and cancellation, what counts as success, and the shape of the result returned to the caller.

## Requirements

### Requirement: Execute by name or id
The library SHALL execute a subscription identified either by endpoint name and subscription name, or by subscription id. The request SHALL accept caller tokens, runtime extra headers, an optional mode override (applied only when allowed; see `execution-modes`), a correlation id (generated if absent), and a cancellation token.

#### Scenario: Correlation id generated
- **WHEN** an execution request has no correlation id
- **THEN** one is generated, and it appears in the result and in the log

### Requirement: URL composition
The final URL SHALL be the base URL and the rendered relative path joined with exactly one `/`. Query parameters from the base URL, the relative path, the query template and API-key auth SHALL be merged, with no duplicate `?` and no empty `&` segments.

#### Scenario: Slash normalization
- **WHEN** the base URL is `https://api.x.com/v1/` and the path is `/orders`
- **THEN** the URL is `https://api.x.com/v1/orders`

#### Scenario: Query merge
- **WHEN** the base URL has `?a=1` and the query template renders `b=2`
- **THEN** the URL query is `a=1&b=2`

### Requirement: Body rules by method
A body SHALL be attached only if the rendered payload is non-empty and the method supports a body. For GET, HEAD and DELETE, a configured payload SHALL be rejected by configuration validation, unless bodies for those methods are explicitly allowed.

#### Scenario: GET with payload template
- **WHEN** a GET subscription has a payload template and bodies are not allowed for GET
- **THEN** validation reports a configuration error

#### Scenario: POST with empty payload
- **WHEN** a POST subscription renders an empty payload
- **THEN** the request is sent with no body content

### Requirement: Timeouts
Each attempt SHALL be limited by the subscription timeout, or the endpoint default if the subscription has none. A timeout SHALL produce error category `Timeout`.

#### Scenario: Slow server
- **WHEN** the server takes longer than the 5-second subscription timeout and no retries are configured
- **THEN** the result has `IsSuccess = false` and error category `Timeout`

### Requirement: Caller cancellation is distinct from timeout
Cancellation by the caller SHALL stop the execution immediately, SHALL NOT be retried, and SHALL surface as `OperationCanceledException` to the caller. A timeout SHALL NOT surface as caller cancellation.

#### Scenario: Caller cancels mid-retry
- **WHEN** the caller cancels during a backoff delay
- **THEN** no further attempts are made, and `OperationCanceledException` is thrown

### Requirement: Success criteria
A response SHALL count as successful when its status code is in the subscription's success status codes (default: any 2xx). Subscriptions MAY additionally define a JSON-path success condition evaluated against the response body.

#### Scenario: 200 with error body
- **WHEN** the success condition is `status eq "ok"` and the API returns 200 with `{"status":"error"}`
- **THEN** the result is a failure with error category `HttpError`

#### Scenario: Custom success code
- **WHEN** the success codes are `200,404` (an idempotent delete) and the API returns 404
- **THEN** the result is a success

### Requirement: Execution result
Every execution SHALL return a result with: success flag, effective mode, status code, sanitized response headers, the response body (bounded), attempt count, duration, error category and message, correlation id, and execution log id when a log was written. Failures other than caller cancellation SHALL be returned as results, not thrown.

#### Scenario: HTTP failure returned, not thrown
- **WHEN** the API returns 500 after all retries
- **THEN** a result with `IsSuccess = false`, status 500 and error category `HttpError` is returned without throwing

### Requirement: Response size cap
The response body SHALL be read up to a configurable maximum (default 1 MB). Larger responses SHALL be truncated, and the result SHALL indicate truncation. The whole body SHALL NOT be buffered first.

#### Scenario: Huge response
- **WHEN** the API streams a 500 MB response
- **THEN** memory use stays bounded, and the result body is truncated with a truncation indicator

### Requirement: Fresh request per attempt
Each attempt SHALL use a newly built request message. Request objects SHALL NOT be reused between attempts or between concurrent executions.

#### Scenario: Retry rebuilds request
- **WHEN** the first attempt fails and is retried
- **THEN** the second attempt sends a complete, valid request with the same headers and body
