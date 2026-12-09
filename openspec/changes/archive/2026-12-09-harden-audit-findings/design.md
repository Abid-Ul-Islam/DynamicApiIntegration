# Design

## D1 – Encrypt only the sensitive values, in place

`TokensJson` keeps its shape: a JSON object of token names. The value of each non-null token listed in `SensitiveTokens` (matched ignoring case) is replaced by Data Protection ciphertext of its JSON text, under purpose `DynamicApiIntegration.Outbox.Tokens.v1` plus the tenant (or `shared`), as `DataProtectionSecretResolver` binds credentials. Names and non-sensitive values stay readable for operators, and no schema change is needed. Without an `IDataProtectionProvider` the enqueue is rejected (`OutboxValidationException`, category `Configuration`) rather than storing plain text. At delivery, a value that cannot be decrypted (no provider, different key ring) fails the attempt with `TokenResolution`, which is not retried, so it is dead-lettered and can be requeued once the key ring is fixed. Messages enqueued before this change are not migrated: no version has been released.

## D2 – Token parity through JSON

`OutboxTokenJson.Options` writes enums by name, `DateTime`, `DateTimeOffset`, `DateOnly` and `TimeOnly` with the "O" format, and strings with the template engine's relaxed escaping. When formatting a JSON string with a format, the template engine tries a date, then a Guid, then a TimeSpan (`c` format); a JSON integer is formatted as `long` (so `D6` works). Direct calls now render `DateOnly` and `TimeOnly` with "O" too, matching `DateTime`. Not covered: a format on an enum token (`{{Status:D}}`) still fails through the outbox.

## D3 – Lease versus execution time

Rather than renewing leases while an attempt runs (a heartbeat, more moving parts), the lease must outlast the longest possible execution: `(Resilience.ExecutionBudget ?? Resilience.MaxExecutionBudget) + Hooks.HandlerTimeout + 30 s`. The default lease rises from 2 to 10 minutes, which also bounds how long a crashed worker's deliveries wait. Several outcome handlers on one subscription run one after another and can exceed one handler timeout; the README says so.

## D4 – Validation at start-up

`OutboxOptions.Validate(resilience, hooks)` returns errors prefixed `Outbox.`; `DynamicApiStartupValidator` takes `OutboxOptions` as an optional dependency and reports them with the other settings errors.

## D5 – Embedded IPv4

`64:ff9b::/96` (NAT64), `2002::/16` (6to4) and `::a.b.c.d` (IPv4-compatible, excluding `::` and `::1`) are unwrapped and checked as IPv4, so NAT64 to a public address still works on IPv6-only networks. `64:ff9b:1::/48` (local-use NAT64, where the IPv4 position varies) and `2001::/32` (Teredo) are blocked outright.

## D6 – Field-name fragments

`LogSanitizerOptions.SensitiveFieldFragments` (default `password`, `secret`, `token`, `apikey`, `privatekey`) applies to JSON, form and query field names after removing `_`, `-` and `.`. This over-redacts some harmless fields (for example `token_type`), which is the safe direction.
