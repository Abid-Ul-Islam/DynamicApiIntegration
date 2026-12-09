# Design

## D1 – Budget check before each retry

The executor checks the remaining budget before starting any attempt after the first; if it is zero or less, it stops with `Timeout`, with the previous attempt's outcome. The existing check (a delay that would exceed the budget is not started) stays; this covers delays that took longer than planned.

## D2 – Sweep at most once per earliest expiry

After a sweep of a full cache, the earliest remaining expiry is stored; until then no sweep can free anything, because every entry has the same time-to-live and entries added later expire later. Invalidation removes entries directly, so it frees room without waiting for a sweep.

## D3 – Expansion claim

Expanding a message is already safe (the status is a concurrency token, so only one expansion is saved); the claim removes the wasted work. Claiming sets `ExpansionLeaseExpiresAtUtc`, itself a concurrency token, so of several workers claiming the same message at once only one saves it (the same win-or-skip save as the delivery claim). The lease reuses `LeaseDuration`: if the claiming worker stops, the message is expanded by another worker once the lease ends. A message stays `Pending` while claimed, so ordering, statistics and cleanup are unchanged. A dedicated status was considered and rejected: every status check would need to learn it.
