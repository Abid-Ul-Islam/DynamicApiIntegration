## MODIFIED Requirements

### Requirement: Body field redaction
Values of configured sensitive field names (default `password`, `secret`, `token`, `apiKey`, `ssn`, `cardNumber`, `cvv`, matched case-insensitively at any depth) SHALL be redacted in JSON and form-encoded request and response bodies and in logged query strings. Bodies whose content type cannot be parsed for redaction SHALL be logged only when the subscription allows raw body logging; otherwise only their size and content type SHALL be logged.

#### Scenario: Nested JSON redaction
- **WHEN** the request body is `{"card":{"cardNumber":"4111..."}}`
- **THEN** the stored body is `{"card":{"cardNumber":"[REDACTED]"}}`

#### Scenario: XML body not logged by default
- **WHEN** the subscription's content type is `application/xml` and raw body logging is off
- **THEN** the stored request body records only the length and the content type

## ADDED Requirements

### Requirement: Sensitive field name fragments
A body, form or query field SHALL also be redacted when its name, with `_`, `-` and `.` removed, contains a configured sensitive fragment (default `password`, `secret`, `token`, `apikey`, `privatekey`, case-insensitive).

#### Scenario: Snake-case secret fields redacted
- **WHEN** a logged response body is `{"access_token":"a","client_secret":"s","expires_in":3600}`
- **THEN** the stored body is `{"access_token":"[REDACTED]","client_secret":"[REDACTED]","expires_in":3600}`
