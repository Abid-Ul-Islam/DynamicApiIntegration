## MODIFIED Requirements

### Requirement: Internal address blocking
By default the library SHALL refuse to connect to loopback, private (RFC 1918 / RFC 4193), link-local (including `169.254.169.254` cloud metadata), unspecified, carrier-grade NAT (`100.64.0.0/10`), benchmarking (`198.18.0.0/15`), multicast and reserved addresses. IPv4 addresses written in IPv6 form SHALL be checked as IPv4. It SHALL check the resolved IP address at connect time, so DNS rebinding cannot get around the check. Consumers MAY allow specific internal ranges.

#### Scenario: Metadata endpoint blocked
- **WHEN** an endpoint's host resolves to `169.254.169.254`
- **THEN** the connection is refused and the result has error category `Configuration`

#### Scenario: Allowed internal range
- **WHEN** the consumer allows `10.20.0.0/16` and the host resolves to `10.20.1.5`
- **THEN** the request proceeds

## ADDED Requirements

### Requirement: IPv4 inside IPv6 addresses
IPv4 addresses embedded in NAT64 (`64:ff9b::/96`), 6to4 (`2002::/16`) and IPv4-compatible IPv6 addresses SHALL be checked as IPv4 against the blocked ranges. Teredo (`2001::/32`) and local-use NAT64 (`64:ff9b:1::/48`) addresses SHALL be refused.

#### Scenario: Metadata endpoint through NAT64 blocked
- **WHEN** an endpoint's host resolves to `64:ff9b::a9fe:a9fe`, the NAT64 form of `169.254.169.254`
- **THEN** the connection is refused
