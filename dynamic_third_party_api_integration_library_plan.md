# Comprehensive Architectural Plan: Dynamic Third-Party API Integration Library (.NET)

## 1. Vision & Dual-Package Architecture

The library is divided into two decoupled NuGet packages so applications can integrate dynamic third-party HTTP APIs using **any storage backend** (Entity Framework Core, Dapper, ADO.NET, Redis, MongoDB, in-memory, or custom repositories) without forcing EF Core dependencies onto non-EF consumers:

1. **`DynamicApiIntegration.Core`**
   * Pure domain models, enums, store abstractions, authentication strategies, token resolution & templating engine, execution modes (`Live`, `Shadow`, `Off`), multiple extra headers support, dynamic event-driven `Triggers` routing (`IApiEventDispatcher` / `ITriggerStore`), unified named outcome hook (`IApiOutcomeHandler` with both success and failure handling), resilience/retry/timeout pipeline (`Microsoft.Extensions.Http.Resilience` / Polly v8 + custom options), secret/PII redaction, execution logging contracts, and `IHttpClientFactory` orchestration.
   * Targets modern .NET (e.g., `net8.0` / `net9.0` / `net10.0` multi-targeting or current LTS/STS) with `Nullable` enabled and `TreatWarningsAsErrors` enforced.

2. **`DynamicApiIntegration.EntityFrameworkCore`**
   * EF Core `IEntityTypeConfiguration<T>` mappings, composite/unique indexes, concurrency tokens (`RowVersion`), `DbContext` mixin/base/extension helpers so consumers can either embed tables into an existing `DbContext` or run a standalone context, and async store implementations.

## 2. Solution & Project Structure

```text
DynamicApiIntegration/
├── DynamicApiIntegration.sln
├── Directory.Build.props                  # Central versions, nullable, analyzers, XML docs
├── src/
│   ├── DynamicApiIntegration.Core/
│   │   ├── Abstractions/
│   │   │   ├── Stores/
│   │   │   │   ├── IEndpointStore.cs
│   │   │   │   ├── IEndpointAuthStore.cs
│   │   │   │   ├── ISubscriptionStore.cs
│   │   │   │   ├── ITriggerStore.cs
│   │   │   │   └── IExecutionLogStore.cs
│   │   │   ├── Hooks/
│   │   │   │   ├── IApiOutcomeHandler.cs
│   │   │   │   └── IApiOutcomeDispatcher.cs
│   │   │   ├── IAuthenticationHandler.cs
│   │   │   ├── IAuthHandlerFactory.cs
│   │   │   ├── IHeaderCollectionBuilder.cs
│   │   │   ├── ISecretResolver.cs
│   │   │   ├── ITokenResolver.cs
│   │   │   ├── ITemplateEngine.cs
│   │   │   ├── IApiExecutionEngine.cs
│   │   │   ├── IApiEventDispatcher.cs
│   │   │   ├── ITriggerConditionEvaluator.cs
│   │   │   ├── IExecutionModeResolver.cs
│   │   │   ├── ILogSanitizer.cs
│   │   │   └── ITimeProvider.cs (or System.TimeProvider)
│   │   ├── Auth/
│   │   │   ├── BearerAuthenticationHandler.cs
│   │   │   ├── BasicAuthenticationHandler.cs
│   │   │   ├── ApiKeyHeaderAuthenticationHandler.cs
│   │   │   ├── ApiKeyQueryAuthenticationHandler.cs
│   │   │   ├── NoAuthenticationHandler.cs
│   │   │   └── DefaultSecretResolver.cs
│   │   ├── Templating/
│   │   │   ├── TokenTemplateEngine.cs
│   │   │   ├── DictionaryTokenResolver.cs
│   │   │   ├── CompositeTokenResolver.cs
│   │   │   └── TokenEvaluationContext.cs
│   │   ├── Execution/
│   │   │   ├── ApiExecutionEngine.cs
│   │   │   ├── ApiEventDispatcher.cs
│   │   │   ├── JsonPathTriggerConditionEvaluator.cs
│   │   │   ├── ExecutionModeResolver.cs
│   │   │   ├── HeaderCollectionBuilder.cs
│   │   │   ├── ApiOutcomeDispatcher.cs
│   │   │   ├── ResiliencePipelineFactory.cs
│   │   │   ├── UriAndQueryBuilder.cs
│   │   │   ├── ContentSerializerFactory.cs
│   │   │   └── DefaultLogSanitizer.cs
│   │   ├── Models/
│   │   │   ├── ApiEndpoint.cs
│   │   │   ├── EndpointAuth.cs
│   │   │   ├── ApiSubscription.cs
│   │   │   ├── ApiTrigger.cs
│   │   │   ├── ApiExecutionLog.cs
│   │   │   ├── HeaderEntry.cs
│   │   │   ├── ApiSuccessContext.cs
│   │   │   ├── ApiFailureContext.cs
│   │   │   ├── TriggerDispatchResult.cs
│   │   │   ├── ExecutionRequest.cs
│   │   │   ├── ExecutionResult.cs
│   │   │   └── Enums/
│   │   │       ├── ExecutionMode.cs
│   │   │       ├── AuthType.cs
│   │   │       ├── HttpMethodType.cs
│   │   │       ├── BackoffStrategy.cs
│   │   │       └── MissingTokenBehavior.cs
│   │   ├── Exceptions/
│   │   │   ├── DynamicApiException.cs
│   │   │   ├── EndpointConfigurationException.cs
│   │   │   ├── TokenResolutionException.cs
│   │   │   └── ApiExecutionTimeoutException.cs
│   │   └── Extensions/
│   │       ├── ServiceCollectionExtensions.cs
│   │       └── DynamicApiBuilder.cs
│   └── DynamicApiIntegration.EntityFrameworkCore/
│       ├── Configurations/
│       │   ├── ApiEndpointConfiguration.cs
│       │   ├── EndpointAuthConfiguration.cs
│       │   ├── ApiSubscriptionConfiguration.cs
│       │   ├── ApiTriggerConfiguration.cs
│       │   └── ApiExecutionLogConfiguration.cs
│       ├── Context/
│       │   ├── DynamicApiDbContext.cs
│       │   └── ModelBuilderExtensions.cs
│       ├── Stores/
│       │   ├── EfEndpointStore.cs
│       │   ├── EfEndpointAuthStore.cs
│       │   ├── EfSubscriptionStore.cs
│       │   ├── EfTriggerStore.cs
│       │   └── EfExecutionLogStore.cs
│       └── Extensions/
│           └── EfCoreServiceCollectionExtensions.cs
└── tests/
    ├── DynamicApiIntegration.Core.Tests/
    └── DynamicApiIntegration.EntityFrameworkCore.Tests/
```

## 3. Domain Models & Store Design

### 3.1 `Endpoints` (`ApiEndpoint`)
Represents a third-party service base configuration.
* `Guid Id` (Primary Key)
* `string Name` (Unique logical name, e.g., `"StripeApi"`, `"CoreBankingGateway"`)
* `string BaseUrl` (e.g., `"https://api.example.com/v1"`)
* `int DefaultTimeoutSeconds` (Default e.g. `30`; validated `> 0`)
* `ExecutionMode ExecutionMode` (`Live`, `Shadow`, `Off` — endpoint-level default mode, default `Live`)
* `bool IsActive` (Soft kill-switch for the entire endpoint)
* `string? Description`
* `string? MetadataJson` (Extensible consumer metadata, e.g., tenant/environment tags)
* `DateTimeOffset CreatedAtUtc` / `DateTimeOffset? UpdatedAtUtc`
* `byte[]? RowVersion` (Optimistic concurrency token)
* Navigation: `EndpointAuth? Auth` (**1:1**), `ICollection<ApiSubscription> Subscriptions` (**1:N**)

### 3.2 `EndPointsAuth` (`EndpointAuth`)
Enforces a strict **1:1 relationship** with `ApiEndpoint` and supports **multiple extra headers** per endpoint.
* `Guid Id` (Primary Key)
* `Guid EndpointId` (Foreign Key to `ApiEndpoint.Id` + **Unique Index** enforcing 1:1)
* `AuthType AuthType` (`None`, `Bearer`, `Basic`, `ApiKeyHeader`, `ApiKeyQuery`)
* Credential fields (can hold literal values, encrypted strings, or secret-key references resolved via `ISecretResolver`):
  * `string? BearerToken`
  * `string? Username`
  * `string? Password`
  * `string? ApiKeyName` (Header name when `ApiKeyHeader`, or query parameter name when `ApiKeyQuery`)
  * `string? ApiKeyValue`
* `bool ResolveSecretsViaResolver` (Flag indicating whether credential fields contain secret keys/URIs rather than plain values)
* `string? ExtraHeadersJson` (Serialized list/collection of multiple extra headers, e.g., `[{"Name":"X-Partner-Code","Value":"ABC","IsSecret":false},{"Name":"X-Tenant-Id","Value":"{{TenantId}}","IsSecret":false}]` or multi-valued headers such as multiple `X-Custom-Tag` entries)
* `ICollection<HeaderEntry>? ExtraHeaders` (Computed/parsed domain view of multiple headers; supports multiple entries with the same or distinct header names, token templates, and secret flags)
* `DateTimeOffset CreatedAtUtc` / `DateTimeOffset? UpdatedAtUtc`
* Navigation: `ApiEndpoint Endpoint`

### 3.3 `Subscription` (`ApiSubscription`)
Represents a specific outbound operation/webhook/API call under an `ApiEndpoint`. Multiple subscriptions can share one `ApiEndpoint` and define their own **multiple extra headers** and optional named outcome handler keys.
* `Guid Id` (Primary Key)
* `Guid EndpointId` (Foreign Key to `ApiEndpoint.Id`)
* `string Name` (Unique within endpoint, e.g., `"CreatePayment"`, `"GetInvoiceStatus"`, `"CancelOrder"`)
* `string? OutcomeHandlerKey` (Optional named key for routing to `IApiOutcomeHandler`; falls back to `Name` or `"{EndpointName}:{Name}"` when null/empty)
* `string RelativePath` (e.g., `"/orders/{{OrderId}}/payments"`)
* `HttpMethodType HttpMethod` (`GET`, `POST`, `PUT`, `DELETE`, `PATCH`)
* `string? QueryTemplate` (e.g., `"expand=customer&since={{LastSync:yyyy-MM-ddTHH:mm:ssZ}}"`)
* `string? PayloadTemplate` (e.g., JSON/XML/form template containing `{{Token}}` placeholders; ignored or validated appropriately for `GET`/`DELETE` when body isn't supported)
* `string ContentType` (Default `"application/json"`)
* `string? ExtraHeadersJson` (Serialized list/collection of multiple subscription-level extra headers, e.g., `[{"Name":"Idempotency-Key","Value":"{{RequestId}}"},{"Name":"X-Region","Value":"eu-west-1"}]`)
* `ICollection<HeaderEntry>? ExtraHeaders` (Parsed collection of multiple extra headers; supports multiple headers and repeated header names)
* `ExecutionMode? ExecutionMode` (Optional subscription-level override for `Live`, `Shadow`, or `Off`; when `null`, inherits `ApiEndpoint.ExecutionMode`)
* `bool ExecuteOutcomeHooksInShadowMode` (Default `false`; controls whether `IApiOutcomeHandler.OnSuccessAsync` runs during `Shadow` mode)
* `int? TimeoutSeconds` (Overrides `ApiEndpoint.DefaultTimeoutSeconds` when present)
* **Retry Policy Configuration**:
  * `int MaxRetryCount` (Default `3`, `0` = no retries)
  * `int RetryDelayMilliseconds` (Base delay, default `500`)
  * `BackoffStrategy BackoffStrategy` (`Constant`, `Linear`, `Exponential`)
  * `bool UseJitter` (Default `true` to prevent thundering herd)
  * `string? RetryOnStatusCodes` (CSV of HTTP status codes, e.g., `"408,429,500,502,503,504"`)
  * `bool RetryOnHttpRequestException` (Default `true`)
  * `bool RetryOnTimeout` (Default `false` or configurable per attempt vs total budget)
* `bool IsActive` (Subscription-level enable/disable switch)
* `DateTimeOffset CreatedAtUtc` / `DateTimeOffset? UpdatedAtUtc`
* Navigation: `ApiEndpoint Endpoint`, `ICollection<ApiTrigger> Triggers` (**1:N**)

### 3.4 `Triggers` (`ApiTrigger`)
Dynamically maps domain/application events (such as order created, updated, deleted, or any custom event key) to one or more `ApiSubscription` targets without hardcoding event routing in application code.
* `Guid Id` (Primary Key)
* `string EventName` (Indexed event/trigger key, e.g., `"Order.Created"`, `"Order.Updated"`, `"Order.Deleted"`, `"Payment.Refunded"`, or any dynamic event name)
* `string Name` (Descriptive trigger rule name, e.g., `"NotifyBillingOnOrderCreated"`)
* `Guid SubscriptionId` (Foreign Key to `ApiSubscription.Id`)
* `string? ConditionExpressionJson` (Optional declarative filter rules evaluated against the event payload, e.g., field equality, `in`, `contains`, numeric comparisons, or logical `and`/`or` groups)
* `string? TokenMappingsJson` (Optional JSON dictionary mapping subscription token names to paths inside the incoming event payload, e.g., `{"OrderId": "order.id", "OrderStatus": "order.status", "TotalAmount": "order.total"}`)
* `bool RunInParallel` (Optional execution hint when multiple triggers share the same `EventName` and `ExecutionOrder`, default `false`)
* `int ExecutionOrder` (Default `0`; determines evaluation/dispatch order for matching triggers)
* `bool IsActive` (Enables or disables the trigger dynamically at runtime)
* `string? Description`
* `DateTimeOffset CreatedAtUtc` / `DateTimeOffset? UpdatedAtUtc`
* Navigation: `ApiSubscription Subscription`

### 3.5 `ExecutionLogs` (`ApiExecutionLog`)
Captures full request/response lifecycle and diagnostic metadata for every execution attempt or overall call.
* `Guid Id` (Primary Key, sequential/UUIDv7 recommended for index locality)
* `Guid? EndpointId` (Nullable in case lookup failed before resolution, or indexed FK)
* `Guid? SubscriptionId`
* `Guid? TriggerId` (Optional ID of the `ApiTrigger` that initiated the call, when triggered by an event)
* `string? TriggerEventName` (Optional event name that fired the trigger, e.g., `"Order.Created"`)
* `string? EndpointName` & `string? SubscriptionName` (Denormalized snapshot so historical logs stay readable even if renamed)
* `ExecutionMode ExecutionMode` (Records whether the run executed in `Live`, `Shadow`, or `Off` mode)
* `string CorrelationId` (Caller-supplied or generated trace/correlation ID)
* `string? TraceId` / `string? SpanId` (`System.Diagnostics.Activity` integration)
* `string HttpMethod`
* `string? ResolvedUrl` (**Sanitized**—sensitive query values masked)
* `string? RequestHeadersJson` (**Sanitized**—`Authorization` and sensitive headers masked; preserves all resolved extra headers in sanitized form)
* `string? RequestBody` (**Sanitized** & length-bounded)
* `int? ResponseStatusCode` (Null in `Shadow` and `Off` modes)
* `string? ResponseHeadersJson` (Length-bounded; null in `Shadow` and `Off` modes)
* `string? ResponseBody` (Length-bounded with truncation indicator; null in `Shadow` and `Off` modes)
* `int AttemptCount` (Total HTTP attempts made; `0` in `Shadow` and `Off` modes)
* `long DurationMs` (Total elapsed milliseconds)
* `bool IsSuccess`
* `string? ErrorCategory` (e.g., `Configuration`, `TokenResolution`, `Authentication`, `TriggerEvaluation`, `Timeout`, `HttpError`, `UnhandledException`)
* `string? ErrorMessage`
* `string? OutcomeHookErrorsJson` (Optional diagnostic record if `OnSuccessAsync` or `OnFailureAsync` threw an exception)
* `DateTimeOffset ExecutedAtUtc` (Indexed for retention/archival queries)

### 3.6 Store Interfaces (`DynamicApiIntegration.Core.Abstractions.Stores`)
All methods accept `CancellationToken cancellationToken = default` and are async-first:
* `IEndpointStore`: `GetByIdAsync`, `GetByNameAsync`, `GetAllAsync` (with paging/active filter options).
* `IEndpointAuthStore`: `GetByEndpointIdAsync`.
* `ISubscriptionStore`: `GetByIdAsync`, `GetByEndpointIdAndNameAsync`, `GetActiveByEndpointIdAsync`.
* `ITriggerStore`: `GetByIdAsync`, `GetActiveByEventNameAsync` (ordered by `ExecutionOrder`), `GetBySubscriptionIdAsync`, `GetAllAsync`.
* `IExecutionLogStore`: `WriteAsync` (or `AddAsync`), plus optional batch/query helper contracts if desired by consumers.
  * *Note*: Consumers can implement `IExecutionLogStore` to write directly to DB, push to a bounded `Channel<ApiExecutionLog>` background worker, or publish to a message broker.

## 4. Advanced Technical Capabilities

### 4.1 Dynamic Event Triggers (`IApiEventDispatcher` & `ITriggerConditionEvaluator`)
Allows any domain event or lifecycle action (such as `Order.Created`, `Order.Updated`, `Order.Deleted`, `Customer.Registered`, or any custom event string) to dynamically invoke configured subscriptions:
* **Event Dispatch Flow (`IApiEventDispatcher.PublishAsync(eventName, eventPayload, options, cancellationToken)`)**:
  1. Queries `ITriggerStore.GetActiveByEventNameAsync(eventName, cancellationToken)` for active triggers matching `eventName` (case-insensitive or configurable normalization).
  2. For each active trigger (in `ExecutionOrder`), evaluates `ConditionExpressionJson` (via `ITriggerConditionEvaluator`) against `eventPayload` if conditions are defined; skips triggers that do not match.
  3. Maps event payload fields to subscription tokens using `TokenMappingsJson` (supporting nested object/JSON paths) merged with any caller-supplied initial tokens and `ITokenResolver` dynamic tokens.
  4. Invokes `IApiExecutionEngine.ExecuteAsync(...)` for the trigger's target `ApiSubscription`, passing `TriggerId` and `TriggerEventName` for traceability in `ApiExecutionLog` and outcome contexts.
  5. Returns a `TriggerDispatchResult` summarizing matched triggers, skipped triggers, per-subscription `ExecutionResult` items, and any trigger-level evaluation errors.
* **Extensible Condition & Mapping**:
  * Support structured JSON conditions (e.g., field path, operator such as `eq`, `neq`, `in`, `notIn`, `gt`, `lt`, `contains`, `exists`, and `and`/`or` combinators) so non-developers or admin UIs can configure dynamic rules without writing code.
  * Allow consumers to replace or extend `ITriggerConditionEvaluator` with custom rule engines if desired.

### 4.2 Execution Modes (`Live`, `Shadow`, `Off`)
Provide a clear `ExecutionMode` enum and `IExecutionModeResolver` so callers, triggers, subscriptions, endpoints, and runtime/environment policies can control external API traffic safely:
* **Precedence Resolution (`IExecutionModeResolver`)**:
  1. Explicit runtime override on `ExecutionRequest.ExecutionModeOverride` (if allowed by global policy, e.g., preventing `Live` calls in a locked-down staging environment).
  2. `ApiSubscription.ExecutionMode` (when non-null).
  3. `ApiEndpoint.ExecutionMode`.
  4. Global default `ExecutionMode` (defaults to `Live`).
* **`ExecutionMode.Live`**:
  * Resolves tokens, builds the URI, merges all extra headers, applies authentication and resilience/retry/timeout policies, **sends the real HTTP request** via `IHttpClientFactory`, captures the response, writes the `ApiExecutionLog` entry, and dispatches `IApiOutcomeHandler.OnSuccessAsync` or `IApiOutcomeHandler.OnFailureAsync`.
* **`ExecutionMode.Shadow`**:
  * Resolves tokens and builds the full target URL, all merged extra headers (with secret redaction), and rendered payload so consumers can verify exact outbound payloads, headers, query strings, and token substitutions safely.
  * **Does NOT call the external third-party API** (no `HttpClient` dispatch, no network I/O, no retries against the external service).
  * **Writes an `ApiExecutionLog` entry** with `ExecutionMode = ExecutionMode.Shadow`, `AttemptCount = 0`, `ResponseStatusCode = null`, `IsSuccess = true`, and the rendered/sanitized request details (`ResolvedUrl`, `RequestHeadersJson`, `RequestBody`).
  * Only dispatches `IApiOutcomeHandler.OnSuccessAsync` when `ApiSubscription.ExecuteOutcomeHooksInShadowMode` is explicitly `true`; otherwise skips side-effect hooks.
  * Returns an `ExecutionResult` indicating shadow execution completed without external dispatch.
* **`ExecutionMode.Off`**:
  * **Does nothing**—no external API call is made, no payload/request log is persisted to `IExecutionLogStore`, no retries or network operations occur, and no outcome handlers are triggered.
  * Returns a lightweight no-op `ExecutionResult` (e.g., `IsSuccess = true`, `Mode = ExecutionMode.Off`, `AttemptCount = 0`) and increments a telemetry counter (`execution.skipped` / `mode=Off`) if observability is enabled.

### 4.3 Multiple Extra Headers, Pluggable Authentication & Secret Resolution
* **Multiple Extra Headers (`HeaderEntry` & `IHeaderCollectionBuilder`)**:
  * Support **multiple extra headers** at three levels:
    1. **Endpoint level** (`EndpointAuth.ExtraHeaders` / `ExtraHeadersJson`): e.g., `X-Api-Version`, `X-Client-App`, `X-Partner-Id`.
    2. **Subscription level** (`ApiSubscription.ExtraHeaders` / `ExtraHeadersJson`): e.g., `Idempotency-Key`, `X-Event-Type`, `X-Webhook-Source`.
    3. **Invocation/runtime level** (`ExecutionRequest.ExtraHeaders`): per-call extra headers passed dynamically at execution time.
  * Support **both** multiple distinct headers *and* multiple values for the same header name (e.g., repeated `X-Custom-Scope` or `Accept` entries), with configurable behavior per header (`Append` vs `Replace` when overriding an earlier header of the same name).
  * Allow token replacement (`{{Token}}`) and optional secret resolution (`IsSecret = true` via `ISecretResolver`) inside extra header values.
* **Auth Handlers (`IAuthenticationHandler`)**:
  * `Bearer`: Sets `Authorization: Bearer <token>`.
  * `Basic`: Encodes `<username>:<password>` as UTF-8 Base64 into `Authorization: Basic <base64>`.
  * `ApiKeyHeader`: Sets `<ApiKeyName>: <ApiKeyValue>` on `HttpRequestMessage.Headers` (handling content headers vs request headers cleanly).
  * `ApiKeyQuery`: Appends `<ApiKeyName>=<ApiKeyValue>` to the final URI query string while preserving existing query parameters and properly URL-encoding values.
  * `None`: No auth credentials added.
* **Header Merge & Precedence**:
  * Apply headers deterministically: Endpoint extra headers -> Subscription extra headers -> Runtime request extra headers -> Authentication handler headers (unless an explicit override mode is configured).
  * Validate header names and values (strip or reject CRLF injection characters `\r`, `\n` and invalid control characters).
* **`ISecretResolver`**:
  * Allows consumers to plug in Azure Key Vault, AWS Secrets Manager, HashiCorp Vault, ASP.NET Core Data Protection, or custom KMS decryption instead of storing raw secrets or secret extra headers in plaintext.

### 4.4 Flexible Token Replacement Engine (`ITemplateEngine` & `ITokenResolver`)
* **Where tokens work**: `RelativePath`, `QueryTemplate`, `PayloadTemplate`, and extra header values (`HeaderEntry.Value`).
* **Token syntax**: Support `{{TokenName}}`, nested paths like `{{Customer.Address.PostalCode}}`, array/indexer access if needed, and format specifiers like `{{CreatedDate:yyyy-MM-dd}}` or `{{Amount:F2}}`.
* **Two-tier resolution model**:
  1. **Caller / Event / Trigger Tokens**: Passed per execution via `ExecutionRequest` or mapped from an event payload via `ApiTrigger.TokenMappingsJson`.
  2. **Dynamic `ITokenResolver` Implementations**: Consumers register one or more `ITokenResolver` services (`ResolveAsync(TokenEvaluationContext, CancellationToken)`) to dynamically compute or fetch tokens at call time (e.g., current UTC timestamp, correlation ID, tenant API token, database sequence, or external lookup).
* **Missing Token Handling (`MissingTokenBehavior`)**:
  * `Throw`: Throws `TokenResolutionException` listing unresolved tokens before any external HTTP request is sent.
  * `LeaveAsIs`: Keeps `{{Token}}` untouched.
  * `ReplaceWithEmpty`: Replaces unresolved token with `""`.

### 4.5 Unified Named Outcome Hook (`IApiOutcomeHandler` & `IApiOutcomeDispatcher`)
Provide a single interface containing both success and failure methods so consumers can handle both outcomes in one place (with default no-op implementations if only one outcome needs custom logic), matched by a key aligned with the subscription name or custom identifier:
* **Single Unified Interface & Context Models**:
  * `IApiOutcomeHandler`:
    * `string HandlerKey { get; }`
    * `Task OnSuccessAsync(ApiSuccessContext context, CancellationToken cancellationToken = default)` (default no-op implementation optional)
    * `Task OnFailureAsync(ApiFailureContext context, CancellationToken cancellationToken = default)` (default no-op implementation optional)
  * `ApiSuccessContext`: Contains `Endpoint`, `Subscription`, `TriggerId`, `TriggerEventName`, `CorrelationId`, `ExecutionMode`, `StatusCode`, `ResponseHeaders`, `ResponseBody`, `ResolvedTokens`, `Duration`, and `ExecutionLogId`.
  * `ApiFailureContext`: Contains `Endpoint`, `Subscription`, `TriggerId`, `TriggerEventName`, `CorrelationId`, `ExecutionMode`, `StatusCode`, `ResponseHeaders`, `ResponseBody`, `Exception`, `AttemptCount`, `IsTransient`, `ResolvedTokens`, `Duration`, and `ExecutionLogId`.
  * `IApiOutcomeDispatcher`: Resolves matching `IApiOutcomeHandler` implementations from DI (supporting `Scoped` / `Transient` lifetimes via `IServiceScopeFactory` or current scope) and invokes `OnSuccessAsync` when `IsSuccess == true` or `OnFailureAsync` when `IsSuccess == false`.
* **Key Matching & Precedence Rules** (case-insensitive lookup):
  1. **Explicit `subscription.OutcomeHandlerKey`** (when configured on the subscription, e.g., `"PaymentSettled"`, allowing multiple subscriptions to share one handler).
  2. **Subscription `Name`** (e.g., `"CreateInvoice"`).
  3. **Scoped composite key `"{EndpointName}:{SubscriptionName}"`** (e.g., `"StripeApi:CreateInvoice"` — prevents name collisions when two endpoints both have a `"Sync"` subscription).
  4. **Global fallback key** (optional default handler registered under `"*"` or `"Default"`, when enabled).
* **Multi-Handler & Ordering Support**:
  * Support multiple `IApiOutcomeHandler` implementations registered for the same key (executed in deterministic order, e.g., optional `int Order` or registration order).

### 4.6 Resilience, Retries, Timeouts & `HttpClientFactory`
* Built on `IHttpClientFactory` and **Polly v8** (`ResiliencePipeline` / `ResiliencePipelineBuilder<HttpResponseMessage>`) so socket exhaustion is avoided and per-subscription retry/backoff/status-code/timeout rules are enforced dynamically.
* **Per-call & Per-attempt Timeouts**:
  * Respect `subscription.TimeoutSeconds ?? endpoint.DefaultTimeoutSeconds` via linked `CancellationTokenSource` (`CancelAfter`) so a slow third-party server cannot hang caller threads indefinitely.
* **Retry Policy**:
  * Retries on transient `HttpRequestException`, `TaskCanceledException` caused by per-attempt timeout (when enabled), and configured status codes (`408`, `429`, `500`, `502`, `503`, `504`).
  * Respects `Retry-After` response header (delta-seconds or HTTP-date) when present on `429` or `503` (with a configurable cap so a huge `Retry-After` doesn't stall workers).
  * Supports `Constant`, `Linear`, and `Exponential` backoff with optional decorrelated/full jitter.

### 4.7 Observability, Telemetry & Security Hygiene
* **OpenTelemetry / `ActivitySource` & `Meter`**:
  * Emit `Activity` spans for event trigger dispatch, execution, retry attempts, and outcome hook dispatch, plus metrics (trigger count, request count, duration histogram, retry count, failure count, outcome hook duration/errors) tagged with event name, endpoint/subscription names, execution mode, and status codes.
* **Log Sanitization (`ILogSanitizer`)**:
  * Redact `Authorization` headers, `ApiKeyHeader` values, `ApiKeyQuery` query string parameters, headers marked as secret or matching sensitive names (e.g., `X-Api-Key`, `X-Secret`, `Cookie`, `Set-Cookie`), and configured sensitive JSON/form keys (e.g., `password`, `secret`, `token`, `apiKey`, `ssn`, `cardNumber`) before writing to `ApiExecutionLog`.
  * Enforce max payload/body size limits (e.g., truncate large responses/requests at `MaxLoggedBodyBytes`, defaulting to e.g. `64 KB`) to prevent database bloat and out-of-memory issues.

## 5. Edge Cases & Defensive Handling

| Category | Edge Case | Planned Handling |
| :--- | :--- | :--- |
| **Dynamic Triggers (`Triggers`)** | Multiple active triggers for the same event (e.g., `"Order.Created"`); no active triggers for an event; malformed filter expression or missing event field; inactive target subscription | Execute matching triggers in `ExecutionOrder` (sequentially or in parallel per `RunInParallel`); treat zero matching triggers as a clean no-op; isolate condition/mapping errors per trigger so one bad trigger doesn't block others; still enforce target subscription's `IsActive` and `ExecutionMode`. |
| **Execution Modes (`Live` / `Shadow` / `Off`)** | `Shadow` mode accidentally calling the live API or writing fake HTTP status codes; `Off` mode still writing logs or triggering retries; environment guardrails blocking `Live` in non-prod | Enforce strict mode branching in `ApiExecutionEngine`: `Shadow` renders URL/all extra headers/payload, skips `HttpClient`, logs the rendered payload with `AttemptCount = 0`; `Off` skips HTTP call, retries, and `IExecutionLogStore` write; allow optional global `MaxAllowedExecutionMode` policy to cap environments at `Shadow` or `Off`. |
| **Unified Named Outcome Hook (`IApiOutcomeHandler`)** | `OnSuccessAsync` or `OnFailureAsync` throws an exception; duplicate subscription names across endpoints; no handler registered; hook firing during `Shadow` or `Off` mode | Catch and isolate hook exceptions so they never fail or alter the primary API `ExecutionResult` (log via `ILogger` and record in `OutcomeHookErrorsJson`); match `OutcomeHandlerKey` -> `Subscription.Name` -> `"{EndpointName}:{SubscriptionName}"` -> optional fallback; treat missing handlers as no-op; skip in `Off` mode and in `Shadow` mode unless `ExecuteOutcomeHooksInShadowMode` is `true`. |
| **Endpoint & Subscription State** | Endpoint or subscription does not exist, or `IsActive == false` | Fail fast with typed exception (`EndpointConfigurationException`) and `IsSuccess = false` result; log attempt (when mode permits) without calling external URL. |
| **1:1 Auth Constraint** | Missing `EndpointAuth` row or duplicate `EndpointAuth` for same `EndpointId` | Default to `AuthType.None` if missing (configurable); enforce unique index on `EndpointAuth.EndpointId` in EF Core and validate 1:1 in domain/store layer. |
| **Multiple Extra Headers** | Duplicate header names across endpoint/subscription/request, multi-value headers, content vs request headers (e.g., `Content-Type`), malformed JSON in `ExtraHeadersJson` | Support multiple entries via `HeaderEntry` collection; support both append and replace semantics; route content headers (`Content-Type`, `Content-Language`, etc.) to `HttpContent.Headers` and others to `HttpRequestMessage.Headers`; fail loudly on invalid JSON or CRLF injection. |
| **URL & Query Joining** | Trailing/leading slashes (`https://api.com/v1/` + `/orders`), existing query params in `BaseUrl` or `RelativePath`, plus `ApiKeyQuery` | Normalize slash boundaries safely; parse and merge query parameters cleanly using `UriBuilder` / `QueryHelpers` without double `?` or broken `&`. |
| **HTTP Methods & Payloads** | `GET` or `DELETE` subscription configured with a `PayloadTemplate`, or `POST`/`PUT` with empty payload | For `GET`/`HEAD`/`DELETE` (unless explicitly allowed by config), avoid attaching an unexpected body or warn/handle cleanly; only set `HttpContent` when payload is non-empty and method supports content. |
| **Token Replacement** | Unresolved tokens, `null` token values, special characters/quotes in JSON payloads or header values, format string errors | Escape values appropriately for JSON string contexts vs URL/query/header contexts; handle `null` safely (`""` or explicit null); catch `IFormatException` on custom format specifiers and surface clear errors. |
| **Authentication & Headers** | Expired/rotating tokens, empty credentials, header injection (`\r\n`) | Resolve tokens/secrets fresh per execution; validate header names/values against control/CRLF characters; define deterministic precedence for endpoint, subscription, and runtime extra headers. |
| **Timeouts & Cancellation** | Caller cancels `CancellationToken` vs per-attempt timeout vs overall execution timeout | Distinguish caller cancellation (`OperationCanceledException` when caller token is canceled) from timeout (`TimeoutRejectedException` / `TimeoutException`) so caller aborts aren't mistakenly retried endlessly. |
| **Retries & Rate Limits** | Non-idempotent `POST` retries, `429 Too Many Requests` with `Retry-After`, huge error responses | Allow per-subscription retry configuration (including `MaxRetryCount = 0` for non-idempotent calls); honor capped `Retry-After`; stream and truncate oversized response bodies. |
| **Logging & Storage Failures** | `IExecutionLogStore` throws an exception or DB is temporarily down | Wrap log persistence in try/catch with non-intrusive error reporting (`ILogger` / diagnostic event) so a logging failure **never** masks or crashes the API call result returned to the caller. |
| **Concurrency & Thread Safety** | Parallel calls sharing `HttpClient` or mutating `HttpRequestMessage` across retries | Never reuse a `HttpRequestMessage` instance across retry attempts—build a fresh `HttpRequestMessage` per attempt inside the resilience pipeline; keep handlers and stores stateless/thread-safe. |
| **EF Core Multi-Tenancy & Migrations** | Consumer already has their own `DbContext` vs wants a dedicated `DbContext`, custom schema/table prefixes | Provide both `DynamicApiDbContext` and `modelBuilder.ApplyDynamicApiIntegrationConfigurations(schema, tablePrefix)` so consumers can embed entities in their existing context and generate migrations cleanly. |

## 6. Phased Implementation Roadmap

1. **Phase 1 — Core Models, Dynamic Triggers, Execution Modes, Multiple Headers, Unified Outcome Hook, Enums & Store Contracts**: Implement `ApiEndpoint`, `EndpointAuth`, `ApiSubscription`, `ApiTrigger`, `ApiExecutionLog`, `HeaderEntry`, `ApiSuccessContext`, `ApiFailureContext`, `TriggerDispatchResult`, `ExecutionMode` (`Live`, `Shadow`, `Off`), `IApiOutcomeHandler` (`OnSuccessAsync` & `OnFailureAsync`), `ITriggerStore`, request/result DTOs, enums, exceptions, and `I*Store` interfaces in `DynamicApiIntegration.Core`.
2. **Phase 2 — Multiple Extra Headers, Authentication & Secrets**: Implement `IHeaderCollectionBuilder` (endpoint + subscription + runtime headers, multi-value/override rules, CRLF validation), `IAuthenticationHandler` strategies (`Bearer`, `Basic`, `ApiKeyHeader`, `ApiKeyQuery`, `None`), and `ISecretResolver`.
3. **Phase 3 — Token Replacement Engine & Trigger Mapping**: Build `ITemplateEngine`, `ITokenResolver`, `ITriggerConditionEvaluator`, payload-to-token path mapping, nested property/format evaluation across paths, queries, payloads, and extra headers, JSON/URL/header-safe escaping, and `MissingTokenBehavior`.
4. **Phase 4 — Execution Engine, Event Trigger Dispatcher, Mode Handling, Outcome Hooks, Resilience & Sanitized Logging**: Implement `ApiExecutionEngine`, `ApiEventDispatcher` (`IApiEventDispatcher`), `IExecutionModeResolver` (`Live`, `Shadow`, `Off`), `IApiOutcomeDispatcher` (key matching & exception isolation for `OnSuccessAsync` and `OnFailureAsync`), `IHttpClientFactory`, Polly v8 retry/backoff/`Retry-After`/timeout policies, per-attempt request cloning, `ILogSanitizer` (including secret/sensitive header redaction), telemetry, and safe `IExecutionLogStore` persistence.
5. **Phase 5 — EF Core Package**: Implement entity configurations (enforcing 1:1 `EndpointAuth`, 1:N `Subscription`, 1:N `ApiTrigger` on `ApiSubscription`, `ExecutionMode`, `ConditionExpressionJson`/`TokenMappingsJson`, and `OutcomeHandlerKey` columns, multiple extra headers JSON/collection support, indexes, `RowVersion`), `DynamicApiDbContext` & `ModelBuilderExtensions`, EF Core stores (`EfTriggerStore`, etc.), and DI registration extensions.
6. **Phase 6 — Testing, Benchmarks & NuGet Packaging**: Add comprehensive unit and integration tests (dynamic `Triggers` for created/updated/deleted/custom events, condition filters, token mapping, `Live`, `Shadow`, and `Off` mode verification, named `IApiOutcomeHandler` routing for success/failure & error isolation, multiple/repeated extra headers, mock `HttpMessageHandler` / `WireMock`, SQLite/SQL Server EF Core tests, concurrency/retry/redaction edge cases), XML documentation, and NuGet packaging configuration.