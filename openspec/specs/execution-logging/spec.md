# execution-logging Specification

## Purpose
Keeps a persistent, sanitized record of every `Live` and `Shadow` execution for debugging and audit, without leaking secrets or personal data and without logging ever breaking the call.

## Requirements

### Requirement: One log record per execution
Each `Live` or `Shadow` execution SHALL write exactly one log record. The record SHALL contain: ids and name snapshots for the endpoint, subscription and trigger; event name; mode; correlation id; trace and span ids; method; sanitized resolved URL, request headers and body; response status, headers and body; attempt count; duration; success flag; error category and message; hook errors; a configuration version marker; and the execution time in UTC.

#### Scenario: Live failure logged
- **WHEN** a `Live` call fails with 502 after 3 attempts
- **THEN** one log record is written, with attempt count 3, status 502 and error category `HttpError`

#### Scenario: Configuration errors logged
- **WHEN** an execution fails because the subscription is inactive, and the mode is not `Off`
- **THEN** a log record is written with error category `Configuration` and no response fields

#### Scenario: Unknown names logged
- **WHEN** an execution names an endpoint or subscription that cannot be found
- **THEN** a log record is written with error category `Configuration` and the names the request gave

### Requirement: Per-attempt detail
The log record SHALL include a compact summary of each attempt: attempt number, status code or exception type, duration, and the delay applied before the next attempt.

#### Scenario: Attempts summarized
- **WHEN** a call succeeds on the third attempt
- **THEN** the log lists three attempts with their outcomes

### Requirement: Credential and header redaction
Before a record is stored, the library SHALL replace with a fixed redaction marker (`[REDACTED]`, the same marker used for sensitive tokens): the `Authorization` header; API key header values; API key query parameters; headers flagged secret; and headers matching the sensitive names list (default `Authorization`, `Cookie`, `Set-Cookie`, `X-Api-Key`, `Proxy-Authorization`, and any name containing `secret`, `token` or `password`).

#### Scenario: Query API key redacted
- **WHEN** a call uses `ApiKeyQuery` with key `api_key`
- **THEN** the stored URL shows `api_key=[REDACTED]`

### Requirement: Body field redaction
Values of configured sensitive field names (default `password`, `secret`, `token`, `apiKey`, `ssn`, `cardNumber`, `cvv`, matched case-insensitively at any depth) SHALL be redacted in JSON and form-encoded request and response bodies and in logged query strings. Bodies whose content type cannot be parsed for redaction SHALL be logged only when the subscription allows raw body logging; otherwise only their size and content type SHALL be logged.

#### Scenario: Nested JSON redaction
- **WHEN** the request body is `{"card":{"cardNumber":"4111..."}}`
- **THEN** the stored body is `{"card":{"cardNumber":"[REDACTED]"}}`

#### Scenario: XML body not logged by default
- **WHEN** the subscription's content type is `application/xml` and raw body logging is off
- **THEN** the stored request body records only the length and the content type

### Requirement: Sensitive field name fragments
A body, form or query field SHALL also be redacted when its name, with `_`, `-` and `.` removed, contains a configured sensitive fragment (default `password`, `secret`, `token`, `apikey`, `privatekey`, case-insensitive).

#### Scenario: Snake-case secret fields redacted
- **WHEN** a logged response body is `{"access_token":"a","client_secret":"s","expires_in":3600}`
- **THEN** the stored body is `{"access_token":"[REDACTED]","client_secret":"[REDACTED]","expires_in":3600}`

### Requirement: Body logging can be disabled
Subscriptions SHALL be able to turn off request and/or response body logging completely, for example for payloads full of personal data.

#### Scenario: Response body disabled
- **WHEN** response body logging is disabled
- **THEN** the stored response body is null and the other fields are populated

### Requirement: Size bounds
Logged bodies and header collections SHALL be truncated at a configurable maximum in UTF-8 bytes (default 64 KB for each body and for the header collection), with an explicit truncation indicator (`…[TRUNCATED]`). Truncation SHALL NOT split a multi-byte character.

#### Scenario: Large request truncated
- **WHEN** a 200 KB request body is logged
- **THEN** 64 KB is stored, and the truncation indicator is set

### Requirement: Logging failures never affect the result
If writing the log record fails, the execution result SHALL still be returned unchanged, and the failure SHALL be reported through the application logger and a metric.

#### Scenario: Log store down
- **WHEN** the log store throws on write
- **THEN** the caller receives the normal execution result, and an error is logged through the application logger

### Requirement: Error messages sanitized
Error messages and exception text stored in logs SHALL have the same redaction applied as URLs and headers.

#### Scenario: Exception contains URL
- **WHEN** a network exception message includes the request URL with an API key parameter
- **THEN** the stored error message shows the key value redacted
