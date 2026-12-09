# Tasks

One milestone (milestone 20): findings 1–7 of the 2026-12-09 audit.

## 1. Fixes

- [x] 1.1 Encrypt sensitive outbox token values with Data Protection; reject sensitive tokens without it; dead-letter undecryptable tokens with `TokenResolution`; verify with enqueue and delivery tests
- [x] 1.2 Validate outbox settings at start-up, including a lease longer than one execution; raise the default lease to 10 minutes; verify with a hosting test and the defaults test
- [x] 1.3 Make outbox tokens render as in a direct call; verify with a parity test over enums, Guids, dates, times, TimeSpans, numbers and strings
- [x] 1.4 Check IPv4 addresses embedded in IPv6 addresses; block Teredo and local-use NAT64; verify with address tests
- [x] 1.5 Redact field names containing a sensitive fragment in bodies, forms and query strings; verify with a sanitizer test
- [x] 1.6 Exclude completed messages from the EF outbox statistics and partition queries; verify that the store contract suites still pass
- [x] 1.7 Update the README; map the new scenarios in `eng/traceability-map.txt`
