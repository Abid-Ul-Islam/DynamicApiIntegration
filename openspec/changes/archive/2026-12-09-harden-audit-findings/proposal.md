# Proposal: Fix the findings of the 2026-12-09 repository audit

## Why

A whole-repository audit on 2026-12-09 found seven problems worth fixing before 1.0 (findings 1–7; the three "nice to have" findings are out of scope):

1. The outbox stored the values of sensitive tokens in plain text.
2. With several workers, a delivery whose execution outlasted its 2-minute lease (the default execution budget is 5 minutes) could be claimed and sent again by another worker.
3. A token could render differently through the outbox than in a direct call (enums as numbers; Guid and TimeSpan formats failed; `D6`-style integer formats failed; non-ASCII strings were escaped differently).
4. IPv4 addresses inside NAT64, 6to4 and IPv4-compatible IPv6 addresses were not checked against the blocked ranges, so on a NAT64 network an endpoint could reach `169.254.169.254`.
5. Log redaction matched body and query field names exactly, so `access_token`, `client_secret` and `api_key` were logged.
6. Outbox settings were never validated: a zero `PollingInterval` made the worker query the database in a tight loop.
7. The outbox backlog count and the partition check scanned completed messages kept for retention.

## What Changes

- Sensitive token values are encrypted with ASP.NET Core Data Protection (bound to the tenant) when enqueued and decrypted at delivery. Enqueuing sensitive tokens without Data Protection is rejected; a delivery whose token cannot be decrypted is dead-lettered with `TokenResolution`.
- Outbox tokens are written to JSON so they render as in a direct call; the template engine formats Guid, TimeSpan and integer values read back from JSON; `DateOnly` and `TimeOnly` render in the round-trip format, like `DateTime`.
- The default lease is 10 minutes. Start-up fails when the lease is not longer than the execution budget plus the outcome handler timeout plus 30 s, and when any outbox setting is out of range.
- IPv4 addresses embedded in IPv6 addresses are checked as IPv4; Teredo and local-use NAT64 are blocked.
- Body, form and query field names are also redacted when, with `_`, `-` and `.` removed, they contain `password`, `secret`, `token`, `apikey` or `privatekey` (configurable).
- The EF outbox store's statistics and claim queries exclude completed messages.

## Impact

- Affected specs: `durable-event-delivery`, `outbound-request-safety`, `execution-logging`.
- Affected code: `DynamicApiIntegration.Core` (outbox, templating, outbound policy, log sanitizer, start-up validation) and the EF outbox store.
- Behaviour changes for consumers: sensitive outbox tokens need `services.AddDataProtection()`; outbox settings that were silently accepted now fail start-up; more fields are redacted in logs; `DateOnly`/`TimeOnly` tokens render as ISO dates and times.
