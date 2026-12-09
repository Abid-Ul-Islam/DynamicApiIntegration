# request-headers Specification

## Purpose
Defines how extra HTTP headers from the endpoint, subscription and runtime levels are combined into one outbound request, including multi-value headers, override rules, secret header values and protection against header injection.

## Requirements

### Requirement: Three header sources merged in fixed order
Extra headers SHALL be applied in this order: endpoint, then subscription, then runtime request, then the headers added by the authentication handler.

#### Scenario: Distinct headers from all levels
- **WHEN** the endpoint defines `X-Api-Version: 2`, the subscription defines `Idempotency-Key: {{RequestId}}`, and the runtime request adds `X-Trace: t1`
- **THEN** the outbound request carries all three headers

### Requirement: Append or replace semantics per header
Each header entry SHALL declare `Append` or `Replace` behavior (default `Replace`). `Replace` removes all earlier values of that header name, compared case-insensitively. `Append` adds a value alongside them.

#### Scenario: Subscription replaces endpoint header
- **WHEN** the endpoint sets `X-Region: us` and the subscription sets `X-Region: eu` with `Replace`
- **THEN** the request carries only `X-Region: eu`

#### Scenario: Repeated header appended
- **WHEN** two entries named `X-Custom-Tag` with values `a` and `b` use `Append`
- **THEN** the request carries both values for `X-Custom-Tag`

### Requirement: Extra headers cannot override authentication by default
Headers set by the authentication handler SHALL win over any extra header with the same name, unless the consumer explicitly allows auth header override.

#### Scenario: Extra Authorization header ignored
- **WHEN** a runtime extra header sets `Authorization: Bearer evil` on a `Bearer`-auth endpoint
- **THEN** the request uses the configured bearer token, and a warning is logged

### Requirement: Content headers routed to request content
Headers that describe the content (such as `Content-Type`, `Content-Language`, `Content-Encoding`) SHALL be set on the request body. Other headers SHALL be set on the request itself. A content header given for a request with no body SHALL be dropped with a warning.

Headers controlled by the HTTP stack (`Host`, `Content-Length`, `Transfer-Encoding`, `Connection`, `Keep-Alive`, `Upgrade`, `TE`, `Trailer`, `Proxy-Connection`) SHALL be dropped with a warning instead of sent.

#### Scenario: Host header dropped
- **WHEN** a subscription defines the extra header `Host: internal.local`
- **THEN** the request is sent to the endpoint's host without that header value, and a warning is logged

#### Scenario: Content-Type override
- **WHEN** a POST subscription with a payload has the extra header `Content-Type: application/vnd.partner+json`
- **THEN** the request body is sent with that content type

### Requirement: Header injection rejected
Header names and values containing CR, LF, NUL or other control characters, after token substitution, SHALL cause the execution to fail with error category `Configuration` before sending. Values SHALL NOT be stripped silently.

#### Scenario: Token value with CRLF
- **WHEN** a header value `{{Name}}` resolves to `x\r\nX-Admin: 1`
- **THEN** execution fails before sending and no request is made

### Requirement: Secret and templated header values
A header entry SHALL support token placeholders in its value, and a secret flag. A flagged value SHALL be resolved through the secret resolver and always redacted in logs.

#### Scenario: Secret partner header
- **WHEN** header `X-Partner-Secret` is flagged secret with reference `kv://partner/secret`
- **THEN** the resolved value is sent, and the stored log shows the header with a redacted value
