# execution-modes Specification

## Purpose
Lets consumers control, per call, subscription, endpoint or environment, whether outbound calls really go out (`Live`), are rendered and logged without being sent (`Shadow`), or are skipped entirely (`Off`).

## Requirements

### Requirement: Mode precedence
The effective mode SHALL be resolved as follows: the runtime override on the request, if global policy allows it (not allowed by default); otherwise the subscription mode, if set; otherwise the endpoint mode; otherwise the global default (`Live`).

#### Scenario: Subscription inherits endpoint
- **WHEN** the subscription mode is null and the endpoint mode is `Shadow`
- **THEN** the effective mode is `Shadow`

#### Scenario: Runtime override
- **WHEN** the endpoint mode is `Live`, the request override is `Shadow`, and overrides are allowed
- **THEN** the effective mode is `Shadow`

#### Scenario: Runtime override ignored by default
- **WHEN** the endpoint mode is `Live`, the request override is `Shadow`, and overrides have not been allowed
- **THEN** the effective mode is `Live`

### Requirement: Environment cap
A global maximum allowed mode (ordered `Off` < `Shadow` < `Live`) SHALL cap the effective mode after precedence is resolved. Neither a runtime override nor stored configuration SHALL be able to exceed the cap.

#### Scenario: Staging capped at Shadow
- **WHEN** the maximum allowed mode is `Shadow` and the subscription mode is `Live`
- **THEN** the call runs in `Shadow` mode, and the log records `Shadow`

#### Scenario: Override cannot escape cap
- **WHEN** the maximum allowed mode is `Off` and the request override is `Live`
- **THEN** the call runs in `Off` mode

### Requirement: Live mode
In `Live` mode the library SHALL render the request, apply headers and authentication, send it with resilience policies, write an execution log, and dispatch outcome hooks.

#### Scenario: Live call
- **WHEN** a `Live` subscription is executed and the API returns 200
- **THEN** one HTTP request is sent, a log with status 200 is written, and the success hook runs

### Requirement: Shadow mode sends nothing
In `Shadow` mode the library SHALL fully render the URL, headers and payload, SHALL NOT perform any network I/O to the third party, and SHALL write a log with mode `Shadow`, attempt count 0, null response fields and `IsSuccess = true`, containing the sanitized rendered request.

#### Scenario: Shadow writes rendered request
- **WHEN** a `Shadow` subscription is executed
- **THEN** no HTTP request is sent, and the log contains the sanitized resolved URL, headers and body with attempt count 0

#### Scenario: Shadow surfaces render errors
- **WHEN** a `Shadow` execution has an unresolved token and the behavior is `Throw`
- **THEN** the result has `IsSuccess = false` with error category `TokenResolution`, just as in `Live` mode

### Requirement: Shadow mode hooks are opt-in
In `Shadow` mode the success hook SHALL run only when the subscription enables hooks in shadow mode. The failure hook SHALL run for render-time failures only when the same flag is enabled.

#### Scenario: Hooks skipped by default
- **WHEN** a `Shadow` execution succeeds and hooks in shadow mode are disabled
- **THEN** no outcome handler runs

### Requirement: Off mode does nothing
In `Off` mode the library SHALL NOT render, resolve secrets, send requests, write execution logs or run hooks. It SHALL return a no-op result (`IsSuccess = true`, mode `Off`, attempt count 0) and increment a skipped-execution metric.

#### Scenario: Off is silent
- **WHEN** an `Off` subscription is executed
- **THEN** there is no HTTP call, no log record and no hook, and the result reports mode `Off`

### Requirement: Mode recorded in results and logs
Every execution result, and every log written, SHALL record the effective mode.

#### Scenario: Result reports mode
- **WHEN** any execution completes
- **THEN** its result carries the effective mode
