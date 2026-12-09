# Proposal: Fix the "nice to have" findings of the 2026-12-09 audit

## Why

The 2026-12-09 audit listed three smaller findings (8–10), left out of `harden-audit-findings`:

8. When the wait before a retry ran past the execution budget (a timer firing late, a slow machine), the next attempt got a negative timeout and the execution threw `ArgumentOutOfRangeException` instead of returning a result.
9. Once the configuration cache was full of unexpired entries, every cache miss scanned all entries looking for expired ones.
10. Every worker read the same pending outbox messages and evaluated their triggers; only one result was saved and the rest was wasted work, multiplied by the number of servers.

## What Changes

- An execution whose budget ran out during a retry wait stops with error category `Timeout` and keeps the last attempt's outcome.
- A full configuration cache is swept for expired entries at most once per earliest expiry, not on every miss.
- A worker claims pending outbox messages (new nullable column `ExpansionLeaseExpiresAtUtc`, a lease as long as `LeaseDuration`) before expanding them; other workers skip claimed messages until the lease ends. `IOutboxStore.GetPendingMessagesAsync` is replaced by `ClaimPendingMessagesAsync`.

## Impact

- Affected specs: `retry-resilience`, `durable-event-delivery`.
- EF Core: one new column on the outbox messages table; consumers add a migration (no version has been released).
- Custom `IOutboxStore` implementations must implement `ClaimPendingMessagesAsync`.
