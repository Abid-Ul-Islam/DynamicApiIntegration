# outbound-request-safety Specification

## Purpose
Prevents stored configuration or token values from turning the library into a server-side request forgery (SSRF) tool, by restricting where outbound requests may go and how redirects are handled.

## Requirements

### Requirement: HTTPS required by default
Outbound requests SHALL use the `https` scheme. Plain `http` SHALL be allowed only when the consumer enables it explicitly; consumers MAY enable it for specific hosts only.

#### Scenario: HTTP base URL rejected
- **WHEN** an endpoint has base URL `http://api.x.com` and insecure HTTP is not enabled
- **THEN** execution fails with error category `Configuration` and nothing is sent

### Requirement: Final host must match the endpoint host
The scheme, host and port of the final rendered URL SHALL equal those of the endpoint's base URL. The final URL SHALL have no user info or fragment, and its path SHALL stay under the base URL's path.

#### Scenario: Token cannot change host
- **WHEN** a rendered path or query would result in a different authority, for example through an `@` or `//` injection
- **THEN** execution fails with error category `Configuration` before sending

#### Scenario: Path cannot leave the base path
- **WHEN** the base URL is `https://api.x.com/v1/` and the relative path is `../admin`
- **THEN** execution fails with error category `Configuration` before sending

### Requirement: Optional host allow-list
When the consumer configures an allow-list of host patterns, only endpoints whose hosts match the list SHALL be executed.

#### Scenario: Host not allowed
- **WHEN** the allow-list is `*.stripe.com` and an endpoint points to `evil.example.com`
- **THEN** execution fails with error category `Configuration`

### Requirement: Internal address blocking
By default the library SHALL refuse to connect to loopback, private (RFC 1918 / RFC 4193), link-local (including `169.254.169.254` cloud metadata), unspecified, carrier-grade NAT (`100.64.0.0/10`), benchmarking (`198.18.0.0/15`), multicast and reserved addresses. IPv4 addresses written in IPv6 form SHALL be checked as IPv4. It SHALL check the resolved IP address at connect time, so DNS rebinding cannot get around the check. Consumers MAY allow specific internal ranges.

#### Scenario: Metadata endpoint blocked
- **WHEN** an endpoint's host resolves to `169.254.169.254`
- **THEN** the connection is refused and the result has error category `Configuration`

#### Scenario: Allowed internal range
- **WHEN** the consumer allows `10.20.0.0/16` and the host resolves to `10.20.1.5`
- **THEN** the request proceeds

### Requirement: IPv4 inside IPv6 addresses
IPv4 addresses embedded in NAT64 (`64:ff9b::/96`), 6to4 (`2002::/16`) and IPv4-compatible IPv6 addresses SHALL be checked as IPv4 against the blocked ranges. Teredo (`2001::/32`) and local-use NAT64 (`64:ff9b:1::/48`) addresses SHALL be refused.

#### Scenario: Metadata endpoint through NAT64 blocked
- **WHEN** an endpoint's host resolves to `64:ff9b::a9fe:a9fe`, the NAT64 form of `169.254.169.254`
- **THEN** the connection is refused

### Requirement: Redirects not followed automatically
Automatic redirect following SHALL be off, and this change offers no setting to turn it on. A 3xx response SHALL be returned as the result, so credentials are never forwarded to another host.

#### Scenario: Cross-host redirect
- **WHEN** the API responds `302 Location: https://other.com/x`
- **THEN** no request is made to `other.com`, and the result carries status 302

### Requirement: No cookies or proxy
The outbound client SHALL NOT store or send cookies, so one tenant's session cannot reach another, and SHALL NOT use the system proxy, because a proxy would bypass the connect-time address check.

#### Scenario: Cookie not replayed
- **WHEN** a response sets a cookie and a second call is made to the same endpoint
- **THEN** the second request carries no `Cookie` header

### Requirement: TLS certificate validation
Server certificates SHALL be validated. The library SHALL NOT offer a setting that disables validation globally. A per-endpoint pinned certificate or a custom CA, if supported, SHALL be opt-in.

#### Scenario: Invalid certificate
- **WHEN** the server presents an expired certificate
- **THEN** the request fails with error category `HttpError`, and no retry bypasses validation
