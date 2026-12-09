# Tasks

Milestones: each numbered section below is one milestone (1–13). Milestones 14–19 are sections 1–6 of `add-transactional-outbox/tasks.md`.

## 1. Solution scaffolding

- [x] 1.1 Create `DynamicApiIntegration.sln` with the `src/` and `tests/` projects from the plan's §2 layout; verify with `dotnet build` that the solution builds
- [x] 1.2 Add `Directory.Build.props` (`TargetFrameworks` `net8.0;net10.0`, Nullable, TreatWarningsAsErrors, analyzers, XML docs, central package versions); verify that a deliberate nullable warning fails the build
- [x] 1.3 Add `.gitignore` and `.editorconfig`, and a CI workflow that runs build and test; verify that CI passes on an empty test run
- [x] 1.4 Verify that the Core project has no EF Core reference (`dotnet list package --include-transitive` shows no `Microsoft.EntityFrameworkCore`)

## 2. Domain model, validation and store contracts (integration-configuration)

- [x] 2.1 Implement the models `ApiEndpoint`, `EndpointAuth`, `ApiSubscription`, `ApiTrigger`, `ApiExecutionLog` and `HeaderEntry`, the enums (`ExecutionMode`, `AuthType`, `HttpMethodType`, `BackoffStrategy`, `MissingTokenBehavior`, `ErrorCategory`, `HeaderMergeBehavior`), `ExecutionRequest` and `ExecutionResult`, and the exception types; verify that they compile and that unit tests cover defaults (mode `Live`, POST retry count 0, content type JSON)
- [x] 2.2 Implement the store interfaces (`IEndpointStore`, `IEndpointAuthStore`, `ISubscriptionStore`, `ITriggerStore`, `IExecutionLogStore`) plus in-memory test implementations; verify with a contract test suite that later also runs against EF
- [x] 2.3 Implement `IntegrationConfigurationValidator` (JSON fields, URLs, status code lists, retry values, header control characters, GET/DELETE body rule, POST retry without idempotency); verify that tests cover each scenario in `specs/integration-configuration` and `specs/api-execution`
- [x] 2.4 Implement the configuration cache with TTL and `Invalidate`, with tenant-prefixed keys; verify the kill-switch-within-TTL and explicit-invalidation scenarios with a fake `TimeProvider`
- [x] 2.5 Add `TenantId` to the models, `TenantScope` to every store method, `ITenantContextAccessor`, tenant id format validation, and the cross-tenant reference rules in the validator; verify with tests for the single-tenant-unchanged, invalid-id, ambient-tenant and cross-tenant-reference scenarios in `specs/tenant-isolation`
- [x] 2.6 Implement tenant-scoped lookups in the in-memory stores, with shared configuration opt-in and tenant records preferred over shared ones on name collision; verify the event-does-not-cross-tenants, by-name, by-id-probing and tenant-override scenarios through the store contract suite

## 3. Templating (token-templating)

- [x] 3.1 Implement the single-pass tokenizer and parser (names, dotted paths, indexers, format specifiers); verify the parser's unit tests, including a value containing `{{...}}` rendering literally
- [x] 3.2 Implement context escapers (path segment, query, JSON string, JSON value, header); verify the path traversal, `@` authority and JSON quote scenarios, plus property and fuzz tests that rendered JSON always parses
- [x] 3.3 Implement `ITokenResolver`, `CompositeTokenResolver` and `DictionaryTokenResolver` with the precedence rules, `MissingTokenBehavior`, null handling, format errors, size and depth limits, and sensitive-token marking; verify tests for every scenario in `specs/token-templating`

## 4. Headers and authentication (request-headers, request-authentication)

- [x] 4.1 Implement `HeaderCollectionBuilder` (three-level merge, Append/Replace, content-header routing, CRLF rejection, auth headers taking precedence); verify tests for each scenario in `specs/request-headers`
- [x] 4.2 Implement the auth handlers (Bearer, Basic, ApiKeyHeader, ApiKeyQuery, None) and `IAuthHandlerFactory`; verify tests, including non-ASCII Basic credentials and query encoding
- [x] 4.3 Implement `ISecretResolver`, `DefaultSecretResolver`, `DataProtectionSecretResolver`, the plain-text credential policy and the startup warning; verify tests for resolver failure, rotation and the refusal of plain text without opt-in

## 5. Outbound safety and the HTTP pipeline (outbound-request-safety, api-execution)

- [x] 5.1 Implement `UriAndQueryBuilder` (slash normalization, query merge, the API key query parameter, the final host-equals-endpoint-host check); verify the URL composition and host-change scenarios
- [x] 5.2 Configure a named `HttpClient` per endpoint, with `AllowAutoRedirect=false`, a `ConnectCallback` IP blocklist with an allow-range option, HTTPS enforcement and an optional host allow-list; verify with tests using a loopback test server that blocked ranges are refused and allowed ranges succeed, and that a 302 to another host is not followed
  - Note: implemented as one named client for all endpoints, wired through `IHttpClientFactory` in 11.1 (design D2): endpoints live in the database and cannot be pre-registered. Cookies and the system proxy are also off.
- [x] 5.3 Implement request building per attempt, body rules, the bounded response reader with a truncation flag, and the success criteria (status codes and the JSON success condition); verify the scenarios in `specs/api-execution` against WireMock.Net, including a streamed oversized response

## 6. Resilience (retry-resilience)

- [x] 6.1 Implement `ResiliencePipelineFactory` (retry conditions, backoff strategies, jitter, `Retry-After` with cap, the overall budget) keyed by endpoint, subscription and configuration version; verify the exponential delay and Retry-After tests with a fake `TimeProvider`
  - Note: superseded by design D1: retries are a hand-written loop that reads the subscription on every execution, so there is no `ResiliencePipelineFactory` and no pipeline keyed by subscription and configuration version. Polly is used for the circuit breaker and concurrency limiter, keyed by tenant and endpoint.
- [x] 6.2 Implement the idempotency key (stable across attempts) and the POST/PATCH retry gating; verify with WireMock that all attempts carry the same key
- [x] 6.3 Implement the circuit breaker and concurrency limiter per endpoint (`CircuitOpen`, `Throttled`); verify the open, half-open and throttle scenarios
- [x] 6.4 Verify that caller cancellation during backoff throws `OperationCanceledException` and that no more attempts are made
- [x] 6.5 Partition the circuit breaker and concurrency limiter by tenant; verify that an open circuit for Acme on a shared endpoint does not block Globex

## 7. Execution modes, engine and logging (execution-modes, api-execution, execution-logging)

- [x] 7.1 Implement `ExecutionModeResolver` with precedence and the `MaxAllowedExecutionMode` cap; verify a table-driven test of every precedence and cap combination
- [x] 7.2 Implement `ApiExecutionEngine`, branching for Live, Shadow and Off, error categorization, and results returned rather than thrown; verify that Shadow makes no HTTP calls (WireMock receives zero requests) and that Off writes no log and runs no hook; also verify the execution-time scenarios from `specs/integration-configuration` (missing auth as `None` and as an error, invalid stored data, inactive endpoint, unknown subscription, cancellation during lookup sends nothing) and the tenant-isolation execution scenarios (invalid tenant id rejected before lookup, probing by id returns the same message as a missing id)
- [x] 7.3 Implement `DefaultLogSanitizer` (header, query and nested JSON/form key redaction, sensitive tokens, raw-body policy, truncation, error message sanitization); verify a test for each scenario in `specs/execution-logging`
- [x] 7.4 Implement log record assembly (one record per execution, attempt summary, configuration version marker, tenant id, `{{TenantId}}` token, tenant passed to secret and token resolvers), with log-store failures isolated; verify that a throwing log store still returns the normal result

## 8. Outcome hooks (outcome-hooks)

- [x] 8.1 Implement `IApiOutcomeHandler` with default no-op methods, and `ApiOutcomeDispatcher` (key resolution order, multiple handlers ordered, a fresh DI scope, a timeout, exception isolation recorded in `OutcomeHookErrorsJson`); verify a test for each scenario in `specs/outcome-hooks`
- [x] 8.2 Verify that hooks are skipped in Off mode and in Shadow mode unless the shadow-hook flag is set

## 9. Event triggers (event-triggers)

- [x] 9.1 Implement `JsonPathTriggerConditionEvaluator` (the JSON condition tree, all operators, depth and node limits); verify operator tests and malformed or oversized condition tests
- [x] 9.2 Implement `ApiEventDispatcher` (case-insensitive matching, ordering, bounded parallelism, token mapping, per-trigger isolation, inactive-subscription skip, cascade depth, payload size limit, `TriggerDispatchResult`); verify tests for each scenario in `specs/event-triggers`

## 10. Observability (observability)

- [x] 10.1 Add `ActivitySource` spans and `Meter` instruments with the allowed tag set (tenant tag on metrics only when opted in); verify with an `ActivityListener`/`MeterListener` test the span nesting and that no URL query or correlation id is used as a tag

## 11. DI registration and docs

- [x] 11.1 Implement `AddDynamicApiIntegration()` / `DynamicApiBuilder` (options, resolvers, handlers, stores, startup configuration validation); verify that a sample host starts and executes a Shadow call end to end
- [x] 11.2 Write a README covering quick start, multi-tenant setup and shared configuration, Key Vault and AWS Secrets Manager resolver samples, secure defaults and how to relax them, the at-most-once delivery limitation, and configuration write access being privileged; verify that the quick start code compiles as a test

## 12. EF Core package (ef-core-storage)

- [x] 12.1 Implement the `IEntityTypeConfiguration` classes (unique indexes per tenant with null-tenant handling for each provider, tenant-leading indexes, foreign keys, the trigger and log indexes, concurrency tokens on all configuration entities, text JSON columns); verify that a migration generated against SQLite contains the expected constraints
- [x] 12.2 Implement `DynamicApiDbContext` and `ApplyDynamicApiIntegrationConfigurations(schema, tablePrefix)`; verify that the embedded-context test produces prefixed and schema-qualified tables
  - Note: the extension is `ApplyDynamicApiIntegrationConfigurations(this ModelBuilder, DbContext context, schema, tablePrefix)`; it takes the context to apply provider-specific rules (design D23).
- [ ] 12.3 Implement the EF stores (no-tracking reads, cancellation) and `AddDynamicApiEntityFrameworkStores()`; verify by running the store contract suite from 2.2 against SQLite and against SQL Server (Testcontainers), and by checking that the concurrency conflict test fails the second save
  - Implemented; contract suite passes on SQLite (EF 8 and EF 10). The SQL Server (Testcontainers) run is still pending: Docker is not available on the development machine. The tests skip without Docker and fail instead when `DYNAMICAPI_REQUIRE_SQLSERVER=1`.
  - 2026-12-09: archived with this task open, at the owner's decision, with the SQL Server run still pending (it covers the outbox store too). CI and the release workflow set `DYNAMICAPI_REQUIRE_SQLSERVER=1`, so the first CI run and every release run it.

## 13. Integration verification and packaging

- [x] 13.1 Run an end-to-end test with the EF stores, WireMock and a published `Order.Created` event through Live, Shadow and Off, for two tenants plus a shared trigger; verify the expected HTTP calls, log records and hook calls, and that no request uses the other tenant's endpoint or credentials
- [x] 13.2 Configure public NuGet.org packaging (MIT `PackageLicenseExpression`, SourceLink, `.snupkg` symbols, package README and icon, XML docs, deterministic builds); verify that `dotnet pack` produces both packages, that `Core.nupkg` has no EF dependency, and that the package validates with `dotnet nuget verify` or NuGet Package Explorer
  - Note: `dotnet nuget verify` only checks signatures (unsigned packages fail NU3004 until NuGet.org signs them on upload), so packages are validated by `eng/verify-packages.sh` plus SDK package validation (`EnablePackageValidation`). SourceLink was verified in a scratch clone with a placeholder remote.
- [x] 13.3 Add a `LICENSE` (MIT) file and a release workflow that publishes to NuGet.org from a version tag using an API key stored as a CI secret; verify with a dry run that packs without pushing
  - Note: verified locally with `eng/release-dry-run.sh`, which runs the workflow's steps; the workflow itself has not run on GitHub because the repository has no remote yet.
- [x] 13.4 Enforce the 1.0 release gate (D19): the release workflow refuses to publish a version `>= 1.0.0` while `openspec/changes/add-transactional-outbox` exists outside `archive/`, and the README and release notes carry the at-most-once warning; verify that a dry run tagged `v1.0.0` fails with a message about the gate and that a dry run tagged `v0.1.0-preview.1` passes

## Workflow follow-up

- `add-transactional-outbox` is specified as a separate change. Remaining recommended follow-ups, in priority order: `add-oauth2-client-credentials-auth`, `add-log-retention`, health checks, and, optionally, `add-configuration-audit-trail` (no compliance need).
- Archive this change once it is implemented and reviewed.
