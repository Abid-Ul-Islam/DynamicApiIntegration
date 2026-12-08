# Spec Delta

## Purpose

Prevents stored configuration or token values from turning the library into a server-side request forgery (SSRF) tool, by restricting where outbound requests may go and how redirects are handled.

## ADDED Requirements

### Requirement: HTTPS required by default
Outbound requests SHALL use the `https` scheme. Plain `http` SHALL be allowed only when the consumer enables it explicitly; consumers MAY enable it for specific hosts only.

#### Scenario: HTTP base URL rejected
- **WHEN** an endpoint has base URL `http://api.x.com` and insecure HTTP is not enabled
- **THEN** execution fails with error category `Configuration` and nothing is sent

### Requirement: Final host must match the endpoint host
The host and port of the final rendered URL SHALL equal the host and port of the endpoint's base URL.

#### Scenario: Token cannot change host
- **WHEN** a rendered path or query would result in a different authority, for example through an `@` or `//` injection
- **THEN** execution fails with error category `Configuration` before sending

### Requirement: Optional host allow-list
When the consumer configures an allow-list of host patterns, only endpoints whose hosts match the list SHALL be executed.

#### Scenario: Host not allowed
- **WHEN** the allow-list is `*.stripe.com` and an endpoint points to `evil.example.com`
- **THEN** execution fails with error category `Configuration`

### Requirement: Internal address blocking
By default the library SHALL refuse to connect to loopback, private (RFC 1918 / RFC 4193), link-local (including `169.254.169.254` cloud metadata), and unspecified addresses. It SHALL check the resolved IP address at connect time, so DNS rebinding cannot get around the check. Consumers MAY allow specific internal ranges.

#### Scenario: Metadata endpoint blocked
- **WHEN** an endpoint's host resolves to `169.254.169.254`
- **THEN** the connection is refused and the result has error category `Configuration`

#### Scenario: Allowed internal range
- **WHEN** the consumer allows `10.20.0.0/16` and the host resolves to `10.20.1.5`
- **THEN** the request proceeds

### Requirement: Redirects not followed automatically
Automatic redirect following SHALL be off. A 3xx response SHALL be returned as the result. Consumers MAY enable following redirects to the same host only, and credentials SHALL never be forwarded to a different host.

#### Scenario: Cross-host redirect
- **WHEN** the API responds `302 Location: https://other.com/x`
- **THEN** no request is made to `other.com`, and the result carries status 302

### Requirement: TLS certificate validation
Server certificates SHALL be validated. The library SHALL NOT offer a setting that disables validation globally. A per-endpoint pinned certificate or a custom CA, if supported, SHALL be opt-in.

#### Scenario: Invalid certificate
- **WHEN** the server presents an expired certificate
- **THEN** the request fails with error category `HttpError`, and no retry bypasses validation
