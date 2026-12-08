# Design

## Context

This is a greenfield project. The only input is `dynamic_third_party_api_integration_library_plan.md` (the "source plan"), which fixes the package split, the project layout (§2), the domain model (§3) and the main technical choices (§4). This design keeps those choices, records the decisions the plan left open, and documents the **gaps found in the plan** together with how each one is closed: either in this change's specs or as a recommended follow-up change. For motivation, see proposal.md, "Why". For behavior, see the specs.

## Goals / Non-Goals

**Goals:**
- Implement the plan's architecture with every behavior captured as a testable spec scenario.
- Make the library **safe by default**. An application that registers the library and points it at a database must not, through misconfiguration, gain an SSRF hole, duplicate payments, leak credentials into logs, or hang on a slow partner.
- Keep `Core` free of storage technology dependencies.

**Non-Goals (this change):**
- Durable or guaranteed delivery (outbox / background queue). See G-R1.
- OAuth2, mTLS or HMAC-signed authentication. See G-S7.
- An admin UI or REST API for configuration, a configuration audit trail, and log retention jobs. See the follow-ups.
- Inbound webhooks (receiving calls from partners).

## Decisions

**D1 – Polly v8 (`Polly.Core` and `Polly.RateLimiting`) for the stateful parts, and a hand-written retry loop.** The circuit breaker and concurrency limiter are Polly pipelines kept per `tenant|endpointId`, because their state must be shared by all subscriptions of an endpoint and separated by tenant. Retries are a small loop that reads the subscription on every execution, so no per-subscription pipeline or configuration-version key is needed. The loop exists because the retry rules (stop when `Retry-After` exceeds the cap, do not start a delay that would exceed the overall budget, gate POST/PATCH on the idempotency key) do not map cleanly onto Polly's retry strategy. Each attempt passes through the breaker and limiter, so a circuit that opens mid-retry stops the retries. *Alternatives:* `Microsoft.Extensions.Http.Resilience` (a handler per `HttpClient`, so it cannot vary per subscription), or Polly's retry strategy with per-subscription keyed pipelines (rejected: more moving parts and the budget and cap rules still need custom code).

**D2 – One named `HttpClient` per endpoint through `IHttpClientFactory`,** with `AllowAutoRedirect = false` and a `SocketsHttpHandler.ConnectCallback` that resolves DNS and rejects blocked IP ranges (this protects against DNS rebinding; see `outbound-request-safety`). *Alternative:* validating the URL host before sending. That alone is insufficient, because DNS can change between the check and the connect.

**D3 – The resilience pipeline wraps the request *builder*, not a built request.** Each attempt calls the builder to create a fresh `HttpRequestMessage`. The rendered strings (URL, headers, body) are computed once per execution and reused, so tokens and secrets resolve once while request objects are never shared.

**D4 – Templating is a hand-written single-pass tokenizer,** not Scriban, Handlebars or string.Replace chains. It gives precise context-aware escaping (path segment, query, JSON string, JSON value, header), guarantees no re-evaluation, and avoids a large dependency. The template's context (JSON, path, and so on) comes from the field it lives in. For JSON payloads, a placeholder inside a string literal gets string escaping, and a bare placeholder gets JSON value serialization.

**D5 – The trigger condition language is a JSON AST** (`{"and":[{"path":"order.total","op":"gt","value":100}]}`) evaluated over `System.Text.Json.JsonElement`, with depth and node limits. It is not a string expression language, so there is no parser attack surface and admin UIs can build it easily.

**D6 – The configuration version marker** is the maximum of `UpdatedAtUtc` (or `RowVersion`) across the endpoint, auth record and subscription. It is stored on each log record, so a log can be tied to the configuration that produced it.

**D7 – Configuration cache:** a small purpose-built cache (`DynamicApiConfigurationCache`, driven by `TimeProvider` so TTL is testable) with a 30 s TTL by default, applied as caching decorators over the store interfaces, plus `IDynamicApiConfigurationCache.InvalidateAll()` / `InvalidateTenant(...)`. Keys include the full tenant scope. "Not found" results are not cached (so probing unknown names cannot grow it), a size cap bounds it, and a load that races an invalidation is discarded. *Alternative:* `IMemoryCache`. Rejected because it has no prefix invalidation and its clock is not `TimeProvider`. Secrets are cached separately by the resolver implementation, never inside the configuration cache.

**D8 – Credentials:** plain-text literals are refused unless `AllowPlainTextCredentials = true` (see `request-authentication`). The EF package does not encrypt columns itself. Consumers either store references for `ISecretResolver`, or use a Data Protection based resolver that the library ships as `DataProtectionSecretResolver`, where the column holds ciphertext.

**D9 – Error categories** form a fixed enum: `Configuration`, `TokenResolution`, `Authentication`, `TriggerEvaluation`, `Timeout`, `HttpError`, `CircuitOpen`, `Throttled`, `UnhandledException`. Telemetry and handlers can rely on it.

## Gap analysis decisions

The source plan was reviewed for security and reliability gaps. **"Spec"** means the gap is closed in this change, and the table names the spec file. **"Follow-up"** means it is recommended as a separate change, because it adds significant scope or needs a product decision.

### Security

| # | Gap in source plan | Risk | Resolution |
|---|---|---|---|
| G-S1 | No SSRF protection. `BaseUrl` comes from the database and tokens flow into the path and query. | Anyone who can edit configuration, or anyone who controls token values, can make the server call `169.254.169.254`, internal admin APIs and so on. | **Spec** `outbound-request-safety`: HTTPS by default, final host equal to the endpoint host, optional host allow-list, IP blocklist checked at connect time. |
| G-S2 | Redirects not addressed. `HttpClient` follows redirects by default and forwards custom API-key headers cross-host. | Credential leak to a third host. | **Spec** `outbound-request-safety`: redirects are off, and credentials are never forwarded cross-host. |
| G-S3 | Path tokens are not encoded. `{{OrderId}}` = `../admin` or `@evil.com`. | Path traversal or authority change. | **Spec** `token-templating`: escaping per path segment, plus the host check. |
| G-S4 | Template re-evaluation is not ruled out. | A token value containing `{{Secret}}` could exfiltrate secrets into a payload. | **Spec** `token-templating`: single-pass rendering. |
| G-S5 | Credentials stored as plain text by default (`ResolveSecretsViaResolver` is optional). | A database dump leaks every partner credential. | **Spec** `request-authentication`: plain text refused unless the consumer opts in. **D8**: Data Protection resolver shipped. |
| G-S6 | Redaction covers only JSON and form keys. Tokens in URL paths, XML bodies and exception messages are not covered. | Personal data (SSN, card numbers) in logs. | **Spec** `execution-logging` and `token-templating`: sensitive tokens, raw-body logging off for unparseable types, body logging can be disabled, error message sanitization. |
| G-S7 | Auth types are limited to static secrets. There is no OAuth2 client credentials (with token caching and refresh), no mTLS, and no HMAC request signing. | Most modern partner APIs (banks, Salesforce, Microsoft Graph, and many webhook receivers) cannot be integrated. | **Follow-up** `add-oauth2-mtls-hmac-auth`. The `IAuthenticationHandler` and `IAuthHandlerFactory` extension points are kept so this needs no breaking change. |
| G-S8 | Configuration write access is unacknowledged. Whoever can insert a trigger row decides where your data goes. | Insider or compromised admin exfiltration. | Documented as a consumer responsibility (proposal "Impact") and mitigated by G-S1. **Follow-up** `add-configuration-audit-trail` (who changed what, when, before and after). |
| G-S9 | No multi-tenant isolation. Triggers are global by event name, and tenant lives only in `MetadataJson`. | In SaaS consumers, tenant A's event fires tenant B's integration. | **Spec** `tenant-isolation` (moved into this change because the package is public and adding tenancy after 1.0 would be breaking; see D18). |
| G-S10 | Unbounded inputs: event payload size, condition complexity, rendered size, response size (only *logged* size was capped). | Memory exhaustion and CPU denial of service. | **Spec** `event-triggers`, `token-templating` and `api-execution`: explicit limits, and response bodies read as a bounded stream. |
| G-S11 | Runtime extra headers can override `Authorization`. | A caller can impersonate a different credential. | **Spec** `request-headers`: auth headers win unless override is explicitly enabled. |
| G-S12 | TLS validation is not mentioned. | Teams disable validation in dev, and the setting leaks to production. | **Spec** `outbound-request-safety`: no global disable switch. |
| G-S13 | No log retention or right-to-erasure path. | GDPR and PCI exposure from long-lived request and response bodies. | **Follow-up** `add-log-retention` (a retention policy and a purge job by age or correlation id). The index on execution time is already specified. |

### Reliability

| # | Gap in source plan | Risk | Resolution |
|---|---|---|---|
| G-R1 | **No durable delivery.** `PublishAsync` runs in-process. If the process crashes or restarts after the business transaction commits but before the HTTP call, the integration is lost silently. Failed calls also have no replay. | Lost payments, lost notifications, and drift between systems. **This is the single biggest gap.** | **Follow-up (high priority)** `add-transactional-outbox`: write events to an outbox table in the same transaction as the business change, run a background dispatcher with leasing, add a dead-letter state, and support manual replay from execution logs. |
| G-R2 | The default `MaxRetryCount = 3` also applies to POST, and there is no idempotency key. | Duplicate charges and duplicate orders at the partner. | **Spec** `retry-resilience`: POST and PATCH default to 0 retries, and retries require a stable idempotency key per execution. |
| G-R3 | No circuit breaker. | A dead partner ties up threads and connections on every call, and retries amplify the load. | **Spec** `retry-resilience`: circuit breaker per endpoint, error category `CircuitOpen`. |
| G-R4 | No overall time budget. Retries × timeout × `Retry-After` can run for minutes. | Caller requests hang, and request threads are exhausted. | **Spec** `retry-resilience`: a total budget, and a `Retry-After` above the cap stops retrying. |
| G-R5 | No outbound concurrency or rate limiting per endpoint. | A burst of parallel triggers hits partner quotas (429s) or exhausts connections. | **Spec** `retry-resilience`: concurrency limit per endpoint. A rate limiter based on partner quota is a possible follow-up. |
| G-R6 | Trigger cascades are unbounded. An outcome handler can publish an event that triggers itself. | Infinite loops and runaway API calls. | **Spec** `event-triggers`: cascade depth limit. |
| G-R7 | No parallelism bound for `RunInParallel`. | Unbounded fan-out. | **Spec** `event-triggers`: maximum degree of parallelism (default 4). |
| G-R8 | "Success" is undefined. Many APIs return 200 with an error body. | Failures are treated as successes and success hooks fire wrongly. | **Spec** `api-execution`: configurable success status codes and a JSON success condition. |
| G-R9 | Configuration is validated only at call time, and the plan has no caching strategy. Every call does 3–4 database lookups, and a kill switch's effect is undefined. | Errors surface in production traffic, the database is a hot path, and kill-switch latency is unknown. | **Spec** `integration-configuration`: a validator on write, re-validation at execution, and a cache with a bounded TTL plus explicit invalidation. |
| G-R10 | No ordering guarantee per entity (`Order.Created` vs `Order.Updated`) under parallelism. | The partner sees an update before the create. | Documented limitation. Ordering is guaranteed only within one dispatch call. Per-key ordering belongs with the outbox follow-up (G-R1), through a partition key. |
| G-R11 | Outcome handlers have no time limit and the DI scope is underspecified. | A slow handler blocks the caller, and scoped services are captured from the wrong scope. | **Spec** `outcome-hooks`: handler timeout and a fresh scope per dispatch. |
| G-R12 | Ambiguity over whether there is one log per call or one per attempt. | Inconsistent analytics and storage growth. | **Spec** `execution-logging`: one record per execution with an embedded attempt summary. |
| G-R13 | `RowVersion` exists only on `ApiEndpoint`. | Lost updates on subscriptions and triggers edited concurrently. | **Spec** `ef-core-storage`: concurrency tokens on all configuration entities. |
| G-R14 | `Shadow` mode still calls `ITokenResolver` and `ISecretResolver`, which may have side effects (database sequences, rate-limited vault). | Shadow is not fully free of side effects. | Documented. Resolvers receive the mode in `TokenEvaluationContext`, so they can return placeholder values in `Shadow` mode. |
| G-R15 | No health checks. | Operators cannot see that the store or a circuit is unhealthy. | Possible follow-up: an `IHealthCheck` for store reachability and open circuits. |

## Risks / Trade-offs

- [Secure defaults break naive usage: HTTPS only, no plain-text secrets, no POST retries] → The startup validator fails with clear messages that name the option to change, and the README has a "local development" section.
- [The connect-time IP check needs a custom `ConnectCallback`, which is subtle with proxies] → When a proxy is configured, the check applies to the target host resolved by the library before sending, and this residual risk is documented.
- [The hand-written templater is security-critical code] → Fuzz and property tests on the escaping contexts (task group 3).
- [Without the outbox (G-R1), delivery is at-most-once if the process crashes] → Stated explicitly in the README. The outbox is the first recommended follow-up.
- [Per-endpoint pipelines held in memory grow with the number of endpoints] → Keyed cache with eviction on configuration version change.

## Migration Plan

Not applicable (greenfield). Releases start at `0.x` pre-release NuGet versions until the outbox and OAuth2 follow-ups land.

## Resolved decisions (2026-12-08)

**D10 – Target frameworks:** both packages multi-target `net8.0;net10.0` (the two current LTS releases).

**D11 – Secret resolvers:** only `DefaultSecretResolver` and `DataProtectionSecretResolver` ship. Azure Key Vault and AWS Secrets Manager adapters are documentation samples in the README, not packages.

**D12 – EF test providers:** SQLite (fast, in-process) and SQL Server through Testcontainers. Both run the store contract suite. PostgreSQL is not covered by CI in this change.

**D13 – Default limits** are kept as specified: configuration cache TTL 30 s, response cap 1 MB, logged body 64 KB, `Retry-After` cap 60 s, cascade depth 5, trigger parallelism 4, hook timeout 30 s.

**D14 – Scope:** this library only sends outbound calls. Inbound webhooks and an admin UI or API for configuration are out of scope.

**D15 – Follow-up order:** `add-transactional-outbox` is specified now as its own change (database outbox table plus a background worker, with a seam for a broker transport, and ordering per partition key). The rest stay deferred: OAuth2 client credentials (the first auth type to add), configuration audit trail, log retention (default 30 days, configurable), and health checks.

**D16 – Distribution:** both packages are published publicly on NuGet.org under the MIT licence, with SourceLink, symbol packages (`.snupkg`), a package README and an icon.

**D17 – Configuration audit trail:** there is no compliance requirement, so `add-configuration-audit-trail` is downgraded to optional and has the lowest follow-up priority.

**D18 – Tenant isolation is built in, optional and explicit.**
- `TenantId` is a nullable `string` (at most 64 characters, ordinal comparison) on `ApiEndpoint`, `ApiSubscription`, `ApiTrigger`, `ApiExecutionLog` and (in the outbox change) `OutboxMessage`. The subscription's tenant is denormalized from its endpoint for indexing, and validation keeps the two equal. `EndpointAuth` inherits its tenant from the endpoint.
- Every configuration store method takes a `TenantScope` (tenant id plus an include-shared flag) as an explicit parameter. `IExecutionLogStore.WriteAsync` takes none: the record's own `TenantId` is the scope, so the two can never disagree. *Alternative:* EF global query filters. Rejected because they are EF-only, easy to bypass with `IgnoreQueryFilters`, and invisible to non-EF stores. An explicit parameter makes every custom store implementation think about tenancy.
- Tenant resolution: an explicit `TenantId` on the request or publish options, otherwise `ITenantContextAccessor` if one is registered, otherwise null.
- Uniqueness when the tenant is null: SQL Server unique indexes already treat NULLs as equal. PostgreSQL needs `NULLS NOT DISTINCT` (PG 15+) and SQLite needs a filtered unique index on `Name WHERE TenantId IS NULL`, so the EF configuration applies a provider-specific index where needed.
- Circuit breaker and concurrency limiter state is keyed by `tenant|endpointId`; configuration cache keys carry the tenant as well.
- A not-found by id in another tenant returns the same error as a truly missing id, so ids can't be probed.

**D19 – Release gate: 1.0 requires the outbox.** Version `1.0.0` of both packages SHALL NOT be published until `add-transactional-outbox` is implemented and archived. Until then, releases are `0.x` pre-release versions, and their README and NuGet release notes state that delivery is at-most-once: a crash or restart during dispatch can lose a call. *Why:* without the outbox, a public 1.0 would invite production use for payment-like calls that can be silently lost (gap G-R1).

## Open Questions

None.
