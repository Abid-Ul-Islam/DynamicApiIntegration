# Proposal: Dynamic Third-Party API Integration Library

## Why

.NET applications usually wire up each third-party HTTP integration (payments, banking, shipping, CRM webhooks) in code. Every URL, credential, header, retry rule and event-to-call mapping is fixed at compile time, and the same plumbing (auth, retries, timeouts, redaction, logging) is written again for every partner. Changing an integration means a code change and a redeploy, and there is no safe way to rehearse outbound calls in non-production environments.

This change sets up a reusable library in which integrations are **data**: endpoints, credentials, operations and event triggers are stored configuration that is resolved and run at runtime, with consistent security and reliability behavior. The source plan is `dynamic_third_party_api_integration_library_plan.md`. This change turns that plan into testable requirements and closes the security and reliability gaps found while reviewing it (see `design.md`, "Gap analysis decisions").

## What Changes

- A new **`DynamicApiIntegration.Core`** package: domain models, storage abstractions, the execution engine, the event-trigger dispatcher, execution modes (`Live` / `Shadow` / `Off`), templating, authentication, header building, resilience, outcome hooks, sanitized execution logging and telemetry. It has no dependency on any storage technology.
- A new **`DynamicApiIntegration.EntityFrameworkCore`** package: entity mappings, constraints, a standalone or embeddable `DbContext`, and EF Core store implementations.
- Hardening beyond the source plan, added as requirements:
  - Outbound request safety: scheme and host allow-listing, blocking private, loopback and cloud-metadata addresses, no cross-host redirects, and URL-encoding of path tokens.
  - Retry defaults that are safe for non-idempotent methods, an automatic idempotency key, a circuit breaker per endpoint, and an overall time budget for each execution.
  - A response size cap applied while the body is read, not only when it is logged.
  - Single-pass templating, so token values are never re-evaluated.
  - Configurable success criteria for responses.
  - Optional tenant isolation, so multi-tenant applications cannot route one customer's events to another customer's integrations.
  - A depth limit on triggers that cascade through outcome handlers.
  - Plain-text credentials refused by default, and configuration validated when it is written as well as when it is used.

## Capabilities

### New Capabilities
- `integration-configuration`: The configuration model (endpoints, 1:1 endpoint auth, subscriptions, triggers), its validation rules and the storage-agnostic store contracts.
- `request-authentication`: Authentication schemes applied to outbound requests and how credential secrets are resolved.
- `request-headers`: Extra headers from endpoint, subscription and runtime levels: how they are merged, multi-value and override rules, and header injection protection.
- `token-templating`: Placeholder substitution in paths, query strings, payloads and headers, including formatting, context-aware escaping and missing-token behavior.
- `event-triggers`: Event-name-driven dispatch to subscriptions, with declarative conditions, payload-to-token mapping, ordering and error isolation.
- `execution-modes`: `Live` / `Shadow` / `Off` behavior, how the mode is resolved by precedence, and environment caps.
- `api-execution`: Building and sending a single outbound call: URL composition, body rules, timeouts, cancellation, success criteria and result shape.
- `outbound-request-safety`: SSRF and redirect protections that apply to every outbound request.
- `retry-resilience`: Retries, backoff, `Retry-After`, the circuit breaker, idempotency keys and the overall execution budget.
- `outcome-hooks`: Named success and failure handlers: key matching, ordering and exception isolation.
- `execution-logging`: Persisted execution records, redaction of secrets and personal data, size limits, and isolation from logging failures.
- `observability`: Tracing spans and metrics for dispatch, execution, retries and hooks.
- `tenant-isolation`: An optional tenant id on configuration, requests and logs, so one deployment can serve many customers without events, credentials or resilience state crossing between them.
- `ef-core-storage`: EF Core persistence of the configuration and logs, including constraints, concurrency and embedding in an existing context.

### Modified Capabilities
None. This is a greenfield project.

## Impact

- **New code:** two NuGet packages and two test projects (see the plan's §2 project layout).
- **Dependencies:** `Microsoft.Extensions.Http`, `Microsoft.Extensions.Http.Resilience` (Polly v8), `Microsoft.Extensions.DependencyInjection.Abstractions`, `Microsoft.Extensions.Logging.Abstractions`, `System.Diagnostics.DiagnosticSource`, and `Microsoft.EntityFrameworkCore` (EF package only).
- **Consumers:** register the library through DI, supply a store implementation (or the EF package) and an optional `ISecretResolver`, `ITokenResolver` and `IApiOutcomeHandler`. Whoever can write integration configuration can direct outbound traffic, so consumers must treat configuration write access as privileged (see `outbound-request-safety`).
- **Out of scope here, recommended as follow-up changes:** transactional outbox delivery (written as `add-transactional-outbox`), OAuth2 client-credentials and mTLS authentication, HMAC request signing, a configuration change audit trail, and log retention and purge jobs. See `design.md`.
