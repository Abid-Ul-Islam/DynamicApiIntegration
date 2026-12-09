# Tasks

One milestone (milestone 21): findings 8–10 of the 2026-12-09 audit.

## 1. Fixes

- [x] 1.1 Stop with `Timeout` when the budget ran out during a retry wait; verify with a test where the wait overruns the budget
- [x] 1.2 Sweep a full configuration cache at most once per earliest expiry; verify that room is reused once an entry expires
- [x] 1.3 Claim pending outbox messages before expanding them (`ClaimPendingMessagesAsync`, column `ExpansionLeaseExpiresAtUtc`); verify with a store contract test of concurrent claims and lease expiry
- [x] 1.4 Update the README; map the new scenarios in `eng/traceability-map.txt`
