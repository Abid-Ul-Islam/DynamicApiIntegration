# DynamicApiIntegration

[![CI](https://github.com/Abid-Ul-Islam/DynamicApiIntegration/actions/workflows/ci.yml/badge.svg)](https://github.com/Abid-Ul-Islam/DynamicApiIntegration/actions/workflows/ci.yml)
![.NET 8 | 10](https://img.shields.io/badge/.NET-8%20%7C%2010-512BD4)
![License: MIT](https://img.shields.io/badge/license-MIT-green)

Call third-party HTTP APIs from configuration stored in your database instead of hand-written client code. Endpoints,
credentials, request templates and event triggers are data; the library renders each request safely, sends it with
retries and a circuit breaker, logs a redacted record of every call, and reports the outcome to your handlers.

> **Calls that must not be lost go through the outbox.** `PublishAsync` and direct executions run inside the calling
> process, at most once. For payments, fulfilment and anything else that must reach a partner, enqueue the event in
> the [transactional outbox](#durable-delivery-with-the-outbox): it is saved in your own database transaction and
> delivered at least once, across crashes and restarts.

## Features

- **Integrations as data.** Endpoints, credentials, request templates and event triggers live in your database, so
  adding or changing a partner call is a configuration change, not a deployment.
- **Safe request rendering.** `{{Token}}` templates for path, query, body and headers, escaped for where each value
  appears; substituted text is never evaluated again.
- **Secrets by reference.** Credentials are stored as references (`env:`, `config:`, Data Protection, or your own
  resolver such as Azure Key Vault or AWS Secrets Manager) and resolved on every call.
- **Live, Shadow and Off.** Shadow builds, resolves and logs the full request without sending it, so a new integration
  can be checked against real traffic first. A global cap keeps staging from ever sending live.
- **Resilience.** Per-subscription retries with backoff and jitter, `Retry-After`, an execution time budget,
  idempotency keys, a circuit breaker and concurrency limits per endpoint and tenant.
- **Event triggers.** Publish `Order.Created` and let stored triggers decide which calls to make, with JSON conditions
  and token mappings from the event payload.
- **Transactional outbox.** Enqueue events in your own database transaction; background workers deliver them at least
  once, in order per partition, with retries, dead letters, requeue and discard, across restarts and several instances.
- **Outbound safety by default.** HTTPS only, no redirects, and no calls to loopback, private, link-local or cloud
  metadata addresses, checked against the resolved IP at connect time.
- **Redacted execution logs.** One record per call, with credentials, sensitive tokens and secret-looking fields
  removed from URLs, headers and bodies.
- **Multi-tenant.** Optional tenant isolation for every lookup, with opt-in shared configuration.
- **Observable.** OpenTelemetry traces and metrics, outcome handlers for your own follow-up logic.
- **Storage-agnostic core.** The core package has no EF Core dependency; the EF Core package supplies tested stores for
  SQL Server and SQLite, or implement the store interfaces yourself.

## How it works

```text
  your code                          DynamicApiIntegration                               partner API
 ───────────                         ─────────────────────                               ───────────
 ExecuteAsync("Partner",       ┌──► load endpoint, auth, subscription (cached, per tenant)
   "CreateOrder", tokens) ─────┤    resolve secret references
                               │    render {{tokens}} into path, query, headers, body
 PublishAsync("Order.Created") │    check outbound policy (https, allowed hosts, resolved IP)
   └► matching triggers ───────┘    send with retries, circuit breaker, time budget ─────────►  POST /orders/42
        (condition + mappings)      decide success (status codes, response condition)  ◄──────  201 Created
                                    write a redacted execution log
 EnqueueAsync(...) in your          call your outcome handlers
   DB transaction ──► outbox table ──► background worker runs the triggers later, at least once
```

## Packages

| Package | Use it for |
| --- | --- |
| `DynamicApiIntegration.Core` | The engine, triggers, outbox logic and store interfaces. No EF Core dependency. |
| `DynamicApiIntegration.EntityFrameworkCore` | Stores, table mappings and concurrency stamps for EF Core (tested on SQL Server and SQLite). Required for the outbox. |

Both target .NET 8 and .NET 10, are MIT licensed, and are released together with the same version.

## Contents

- [Install](#install)
- [Quick start](#quick-start)
- [Your first integration, end to end](#your-first-integration-end-to-end)
- [Try it in the browser: the demo site](#try-it-in-the-browser-the-demo-site)
- [How configuration is modelled](#how-configuration-is-modelled)
- [Storing configuration with EF Core](#storing-configuration-with-ef-core)
- [Execution modes](#execution-modes)
- [Secrets](#secrets)
- [Multi-tenant applications and shared configuration](#multi-tenant-applications-and-shared-configuration)
- [Secure defaults and how to relax them](#secure-defaults-and-how-to-relax-them)
- [Retries, idempotency and the circuit breaker](#retries-idempotency-and-the-circuit-breaker)
- [Event triggers](#event-triggers)
- [Durable delivery with the outbox](#durable-delivery-with-the-outbox)
- [Outcome handlers](#outcome-handlers)
- [Execution logs](#execution-logs)
- [Observability](#observability)
- [Configuration write access is privileged](#configuration-write-access-is-privileged)
- [Troubleshooting](#troubleshooting)
- [Building and testing from source](#building-and-testing-from-source)
- [Repository layout](#repository-layout)
- [How changes are specified](#how-changes-are-specified)
- [Releasing](#releasing)
- [License](#license)

## Install

```shell
dotnet add package DynamicApiIntegration.Core
dotnet add package DynamicApiIntegration.EntityFrameworkCore   # optional: EF Core stores and the outbox
```

## Quick start

Register the library, a store for the configuration, and optionally outcome handlers. Then execute subscriptions
directly or publish events.

<!-- quickstart -->
```csharp
using DynamicApiIntegration.Core.Abstractions;
using DynamicApiIntegration.Core.DependencyInjection;
using DynamicApiIntegration.Core.Hooks;
using DynamicApiIntegration.Core.Models;
using DynamicApiIntegration.Core.Triggers;
using Microsoft.Extensions.DependencyInjection;

namespace MyApp;

public static class IntegrationSetup
{
    public static IServiceCollection AddPartnerIntegrations(this IServiceCollection services)
    {
        services
            .AddDynamicApiIntegration(options =>
            {
                // Start in Shadow: requests are fully built and logged, but nothing is sent.
                options.Execution.MaxAllowedExecutionMode = ExecutionMode.Shadow;
            })
            .UseStore<MyIntegrationStore>()                          // your store, or the EF Core package
            .AddOutcomeHandler<CreateOrderOutcomeHandler>("CreateOrder");
        return services;
    }
}

public sealed class OrderService(IApiExecutionEngine engine, IApiEventDispatcher events)
{
    // Run one subscription directly...
    public Task<ExecutionResult> SendOrderAsync(int orderId, CancellationToken cancellationToken) =>
        engine.ExecuteAsync(
            new ExecutionRequest
            {
                EndpointName = "Partner",
                SubscriptionName = "CreateOrder",
                Tokens = new Dictionary<string, object?> { ["OrderId"] = orderId },
            },
            cancellationToken);

    // ...or publish an event and let the stored triggers decide what to call.
    public Task<TriggerDispatchResult> OrderCreatedAsync(string orderJson, CancellationToken cancellationToken) =>
        events.PublishAsync(new EventPublishRequest { EventName = "Order.Created", Payload = orderJson }, cancellationToken);
}

public sealed class CreateOrderOutcomeHandler : IApiOutcomeHandler
{
    public ValueTask OnFailureAsync(ApiFailureContext context, CancellationToken cancellationToken)
    {
        // Alert, compensate or schedule a retry. Exceptions here never change the execution result.
        return ValueTask.CompletedTask;
    }
}
```

`MyIntegrationStore` is your implementation of the store interfaces (`IEndpointStore`, `IEndpointAuthStore`,
`ISubscriptionStore`, `ITriggerStore`, `IExecutionLogStore`); `UseStore<T>()` registers it for every interface it
implements. The library checks its settings and stores when the host starts and stops start-up with a message naming
the setting to change.

Results are returned, not thrown: check `ExecutionResult.IsSuccess` and `ErrorCategory` (`Configuration`,
`TokenResolution`, `Authentication`, `TriggerEvaluation`, `Timeout`, `HttpError`, `CircuitOpen`, `Throttled`,
`UnhandledException`). Only cancellation by your own token throws.

## Your first integration, end to end

Configuration is ordinary rows. In a real application an admin screen writes them; here they are added in code. This
example calls `POST https://api.partner.com/v1/orders/{id}` with a bearer token kept in configuration, and does it
automatically whenever an order is created.

```csharp
var now = DateTimeOffset.UtcNow;
var endpoint = new ApiEndpoint
{
    Id = Guid.NewGuid(),
    Name = "Partner",
    BaseUrl = "https://api.partner.com/v1",
    DefaultTimeoutSeconds = 10,
    ExecutionMode = ExecutionMode.Shadow,     // switch to Live once the logged requests look right
    IsActive = true,
    CreatedAtUtc = now,
};
var auth = new EndpointAuth
{
    Id = Guid.NewGuid(),
    EndpointId = endpoint.Id,
    AuthType = AuthType.Bearer,
    BearerToken = "config:Partner:ApiToken",  // a reference; the token itself stays in user secrets or a vault
    ResolveSecretsViaResolver = true,
    CreatedAtUtc = now,
};
var createOrder = new ApiSubscription
{
    Id = Guid.NewGuid(),
    EndpointId = endpoint.Id,
    Name = "CreateOrder",
    HttpMethod = HttpMethodType.Post,
    RelativePath = "/orders/{{OrderId}}",
    PayloadTemplate = """{"id":{{OrderId}},"customer":"{{Customer}}","total":{{Total}}}""",
    MaxRetryCount = 2,
    RetryDelayMilliseconds = 500,
    BackoffStrategy = BackoffStrategy.Exponential,
    EnableIdempotencyKey = true,              // lets the POST be retried safely
    LogRequestBody = true,
    LogResponseBody = true,
    IsActive = true,
    CreatedAtUtc = now,
};
var onOrderCreated = new ApiTrigger
{
    Id = Guid.NewGuid(),
    EventName = "Order.Created",
    Name = "Send paid orders to the partner",
    SubscriptionId = createOrder.Id,
    ConditionExpressionJson = """{"path":"order.status","op":"eq","value":"paid"}""",
    TokenMappingsJson = """{"OrderId":"order.id","Customer":"order.customer","Total":"order.total"}""",
    IsActive = true,
    CreatedAtUtc = now,
};

db.Add(endpoint);
await db.SaveChangesAsync();
db.AddRange(auth, createOrder);
await db.SaveChangesAsync();
db.Add(onOrderCreated);
await db.SaveChangesAsync();
```

Validate rows before saving them from an admin API with `IntegrationConfigurationValidator`: it returns errors (such
as an unclosed `{{` or a malformed condition) and warnings (such as a POST with retries but no idempotency key).

Then either call the subscription directly, or publish the event and let the trigger decide:

```csharp
// Direct: you choose the call and pass the tokens.
var result = await engine.ExecuteAsync(new ExecutionRequest
{
    EndpointName = "Partner",
    SubscriptionName = "CreateOrder",
    Tokens = new Dictionary<string, object?> { ["OrderId"] = 42, ["Customer"] = "alice", ["Total"] = 150m },
}, cancellationToken);

// Event: the trigger runs because order.status is "paid"; its mappings fill the tokens from the payload.
var dispatch = await events.PublishAsync(new EventPublishRequest
{
    EventName = "Order.Created",
    Payload = """{"order":{"id":42,"customer":"alice","total":150,"status":"paid"}}""",
}, cancellationToken);
```

The partner receives:

```http
POST /v1/orders/42 HTTP/1.1
Host: api.partner.com
Authorization: Bearer <the resolved token>
Idempotency-Key: 6f1c...
Content-Type: application/json

{"id":42,"customer":"alice","total":150}
```

and the execution log stores the same request with `Authorization: [REDACTED]`, the response, the status, the attempts
and their timings. While the endpoint is in `Shadow`, the request is built and logged exactly like this but not sent.

## Try it in the browser: the demo site

[`samples/DemoSite`](samples/DemoSite) is a small ASP.NET Core app with a browser UI that uses the real library
(through project references) and a local SQLite file. It is the quickest way to see every feature working:

```shell
cd samples/DemoSite
dotnet run
# open http://localhost:5080
```

| Tab | What you can do |
| --- | --- |
| **1 · Configure** | Create and edit endpoints (with auth), subscriptions and triggers, validated by the library as you save. |
| **2 · Run** | Execute a subscription with your own tokens, or publish an event now or through the outbox. |
| **3 · Monitor** | Watch outbox messages and deliveries, requeue or discard dead letters, read the stored execution logs. |
| **Test partner** | A fake partner API inside the app that can answer OK, fail once, always fail with 503 or 400, or be too slow. |
| **Shop example** | Save an order and notify the partner directly, by event, or through the outbox in one transaction. |

It starts with an example configuration: a `Partner` endpoint with a bearer token reference, `CreateOrder` and
`NotifyLargeOrder` subscriptions, and two `Order.Created` triggers, one with a `total > 100` condition. The
**Reset demo data** button restores it. The demo relaxes the outbound policy for `localhost` and uses short outbox
delays so retries and dead letters show up within seconds; do not copy those settings into production.

## How configuration is modelled

| Record | Holds |
| --- | --- |
| `ApiEndpoint` | Name, base URL, default timeout, execution mode, active flag, optional tenant. |
| `EndpointAuth` | One per endpoint: `None`, `Bearer`, `Basic`, `ApiKeyHeader` or `ApiKeyQuery`, with secret references. |
| `ApiSubscription` | One operation on an endpoint: method, relative path, query and payload templates, extra headers, retries, success rules, logging flags. |
| `ApiTrigger` | Runs a subscription when an event is published, optionally only when a JSON condition matches. |
| `ApiExecutionLog` | One record per execution, written by the library. |

Templates use `{{Token}}` placeholders in the relative path, query, payload and header values: `{{OrderId}}`,
`{{Customer.Address.PostalCode}}`, `{{Items[0].Sku}}`, `{{CreatedDate:yyyy-MM-dd}}`. Values are escaped for where they
appear (path segment, query, JSON string or value, header), and substituted text is never evaluated again. Token values
come from, lowest to highest precedence: registered `ITokenResolver`s, values mapped from an event payload, and the
tokens passed by the caller. `{{TenantId}}` and `{{CorrelationId}}` are always available. Mark tokens as sensitive
(`ExecutionRequest.SensitiveTokens`) to have them redacted in logs, telemetry and handler contexts.

## Storing configuration with EF Core

```shell
dotnet add package DynamicApiIntegration.EntityFrameworkCore
```

Either use the standalone context:

```csharp
services.AddDbContextFactory<DynamicApiDbContext>(o => o.UseSqlServer(connectionString));
services.AddDynamicApiIntegration().AddDynamicApiEntityFrameworkStores();
```

or put the tables in your own context, optionally in their own schema and with a table prefix:

```csharp
public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyDynamicApiIntegrationConfigurations(this, schema: "integrations", tablePrefix: "dai_");
}

services.AddDbContextFactory<ShopContext>(o => o.UseSqlServer(connectionString).AddDynamicApiConcurrencyStamps());
services.AddDynamicApiIntegration().AddDynamicApiEntityFrameworkStores<ShopContext>();
```

Create the tables with your usual migrations. Start-up fails with a clear message if the context factory, the
mappings or `AddDynamicApiConcurrencyStamps()` is missing.

- **A context factory is required.** Every store call uses its own short-lived context: triggers can run in parallel,
  and writing an execution log never saves changes pending in your own unit of work. Reads do not track entities.
- **Concurrent edits fail instead of overwriting.** Endpoints, auth records, subscriptions and triggers carry a
  `ConcurrencyStamp` that changes on every save; a save based on an outdated copy throws
  `DbUpdateConcurrencyException`. Admin APIs should send back the stamp they loaded.
- **Constraints:** endpoint names are unique per tenant (shared endpoints count as one tenant), one auth record per
  endpoint, subscription names unique per endpoint, foreign keys from auth and subscriptions to endpoints and from
  triggers to subscriptions. Deleting an endpoint deletes its auth record; it is refused while subscriptions exist.
  Logs have no foreign keys, so they outlive the configuration, and are indexed on execution time, correlation id,
  subscription and tenant.
- **Providers:** SQL Server and SQLite are tested. JSON columns are plain text, so other relational providers work too.
  Names and event names are matched ignoring case: SQL Server's default collation does this and SQLite columns use
  `NOCASE`; on PostgreSQL they follow the database collation, which is case-sensitive by default. Tenant ids are always
  compared exactly. On SQLite, dates are stored as sortable integers so that log retention queries work.

## Execution modes

| Mode | Behaviour |
| --- | --- |
| `Live` | Builds and sends the request; logs it; runs outcome handlers. |
| `Shadow` | Builds the full request, resolves secrets and checks the outbound policy, logs it, but sends nothing. Outcome handlers run only if the subscription sets `ExecuteOutcomeHooksInShadowMode`. |
| `Off` | Does nothing and logs nothing; returns success. |

The mode comes from the request override (only if `Execution.AllowRuntimeModeOverride` is on), then the subscription,
then the endpoint, then `Execution.DefaultExecutionMode`, and is capped at `Execution.MaxAllowedExecutionMode`. Set the
cap to `Shadow` in staging so that no environment can send live traffic by accident.

## Secrets

Credential fields of an auth record marked `ResolveSecretsViaResolver` hold *references*, resolved on every execution
through `ISecretResolver`. The default resolver understands `env:NAME` (environment variable) and
`config:Section:Key` (`IConfiguration`, so user secrets and configuration providers work). Literal credentials are
refused unless you set `Authentication.AllowPlainTextCredentials`.

To keep ciphertext in the database instead, use ASP.NET Core Data Protection: call `services.AddDataProtection()` and
`.UseDataProtectionSecretResolver()`. Values are protected per owning tenant, so one tenant's ciphertext cannot be used
by another.

Resolvers receive a `SecretReference` with the reference text, the field, the endpoint name, the executing tenant and
the tenant that owns the auth record (`OwnerTenantId`). Scope secret names by `OwnerTenantId` so that a tenant can only
reach its own secrets. The resolver is called on every execution; cache briefly inside it if your secret store is slow
or rate-limited.

These samples are not compiled with the library; they need the Azure or AWS SDK packages.

**Azure Key Vault** (`Azure.Security.KeyVault.Secrets`):

```csharp
public sealed class KeyVaultSecretResolver(SecretClient client) : ISecretResolver
{
    // Stored value: "kv:partner-api-token". Secrets of tenant "acme" are named "acme--partner-api-token".
    public async ValueTask<string?> ResolveAsync(SecretReference reference, CancellationToken cancellationToken)
    {
        if (!reference.Reference.StartsWith("kv:", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unsupported secret reference for {reference.Field}.");
        }

        var name = reference.Reference["kv:".Length..];
        if (reference.OwnerTenantId is { } tenant)
        {
            name = $"{tenant}--{name}";
        }

        try
        {
            KeyVaultSecret secret = await client.GetSecretAsync(name, cancellationToken: cancellationToken);
            return secret.Value;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null; // reported as an Authentication failure before anything is sent
        }
    }
}

// Registration
services.AddSingleton(new SecretClient(new Uri("https://my-vault.vault.azure.net/"), new DefaultAzureCredential()));
services.AddDynamicApiIntegration().UseSecretResolver<KeyVaultSecretResolver>();
```

**AWS Secrets Manager** (`AWSSDK.SecretsManager`):

```csharp
public sealed class SecretsManagerResolver(IAmazonSecretsManager client) : ISecretResolver
{
    // Stored value: "aws:partner/api-token". Secrets of tenant "acme" live under "acme/partner/api-token".
    public async ValueTask<string?> ResolveAsync(SecretReference reference, CancellationToken cancellationToken)
    {
        if (!reference.Reference.StartsWith("aws:", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Unsupported secret reference for {reference.Field}.");
        }

        var id = reference.Reference["aws:".Length..];
        if (reference.OwnerTenantId is { } tenant)
        {
            id = $"{tenant}/{id}";
        }

        try
        {
            var response = await client.GetSecretValueAsync(new GetSecretValueRequest { SecretId = id }, cancellationToken);
            return response.SecretString;
        }
        catch (ResourceNotFoundException)
        {
            return null;
        }
    }
}

// Registration
services.AddAWSService<IAmazonSecretsManager>();
services.AddDynamicApiIntegration().UseSecretResolver<SecretsManagerResolver>();
```

## Multi-tenant applications and shared configuration

Single-tenant applications can ignore this section: leave every `TenantId` null.

Endpoints, subscriptions and triggers carry an optional `TenantId`. Every lookup is limited to the tenant of the
request, so a tenant can neither run nor discover another tenant's configuration (an id from another tenant behaves
exactly like an id that does not exist). Publishing `Order.Created` for tenant `acme` runs only Acme's triggers, with
Acme's endpoints and credentials.

The tenant comes from `ExecutionRequest.TenantId` / `EventPublishRequest.TenantId`, or, when not given, from an
`ITenantContextAccessor` you register:

```csharp
public sealed class HttpTenantAccessor(IHttpContextAccessor http) : ITenantContextAccessor
{
    public string? TenantId => http.HttpContext?.User.FindFirst("tenant")?.Value;
}

services.AddDynamicApiIntegration().UseTenantAccessor<HttpTenantAccessor>();
```

**Shared configuration.** With `options.Execution.Validation.EnableSharedConfiguration = true`, records with a null
tenant are shared: a tenant request also sees them, for example an internal analytics endpoint and a shared trigger
that posts every tenant's events with `{{TenantId}}` in the payload. When a tenant has its own endpoint with the same
name as a shared one, the tenant's own endpoint is used. A trigger can only target a subscription of its own tenant
or a shared one. Circuit breakers and concurrency limits are kept per tenant, so one tenant's failures never open the
circuit for another.

Metrics do not carry the tenant id unless you set `Execution.IncludeTenantInMetrics` (and `Events.IncludeTenantInMetrics`);
spans always carry it.

## Secure defaults and how to relax them

The defaults are chosen so that a misconfigured row cannot turn the application into an open proxy, leak credentials or
duplicate payments.

| Default | To change it |
| --- | --- |
| Only `https` URLs are called. | `OutboundSafety.InsecureHttpHosts.Add("localhost")` for specific hosts (preferred), or `OutboundSafety.AllowInsecureHttp = true` (logs a warning at start-up). |
| Loopback, private, link-local, multicast and other internal addresses are blocked, checked against the resolved IP when connecting (so DNS rebinding does not help). IPv4 addresses inside IPv6 ones (NAT64, 6to4, IPv4-mapped and IPv4-compatible) are checked as IPv4; Teredo and local-use NAT64 are blocked. | `OutboundSafety.AllowedInternalRanges.Add("10.20.0.0/16")`. |
| Any public host may be called. | Restrict with `OutboundSafety.AllowedHosts.Add("api.partner.com")` (`*.partner.com` allowed). |
| Redirects are not followed; no cookies; no proxy; certificate validation cannot be turned off. | Not configurable. |
| Paths cannot leave the endpoint's base path (`..`, absolute URLs and encoded tricks are rejected). | Not configurable. |
| Literal credentials in the database are refused. | `Authentication.AllowPlainTextCredentials = true` (logs a warning at start-up). |
| Auth headers win over extra headers with the same name. | `Authentication.AllowAuthHeaderOverride = true`. |
| A missing auth record means "no authentication". | Tighten with `Authentication.TreatMissingAuthAsError = true`. |
| POST and PATCH are never retried unless the subscription sends an idempotency key. | Set `EnableIdempotencyKey` on the subscription. |
| Callers cannot override the stored execution mode. | `Execution.AllowRuntimeModeOverride = true` (still capped by `MaxAllowedExecutionMode`). |
| Responses are read up to 1 MB. | `OutboundSafety.MaxResponseBytes`. |
| Logged bodies: sensitive JSON and form fields redacted (fields named in `SensitiveFieldNames`, or whose name contains `password`, `secret`, `token`, `apikey` or `privatekey` once `_`, `-` and `.` are removed, so `access_token` and `client_secret` count), other content types not logged, 64 KB maximum. The same names are redacted in logged query strings. | `AllowRawBodyLogging`, `LogRequestBody`, `LogResponseBody` on the subscription; `LogSanitizer` options. |
| Shared (tenant-less) configuration is not visible to tenants. | `Execution.Validation.EnableSharedConfiguration = true`. |
| Outcome handlers under `*` are not used. | `Hooks.EnableFallbackHandlers = true`. |

**Local development.** Partner sandboxes and mock servers often run on `http://localhost`. Relax only in development:

```csharp
builder.Services.AddDynamicApiIntegration(options =>
{
    if (builder.Environment.IsDevelopment())
    {
        options.OutboundSafety.InsecureHttpHosts.Add("localhost");
        options.OutboundSafety.AllowedInternalRanges.Add("127.0.0.0/8");
        options.OutboundSafety.AllowedInternalRanges.Add("::1/128");
    }
});
```

## Retries, idempotency and the circuit breaker

Each subscription sets its retry count, delay, backoff (`Constant`, `Linear`, `Exponential`) with optional jitter, and
which status codes and errors are retried (default 408, 429, 500, 502, 503, 504 and network errors; per-attempt timeouts only with `RetryOnTimeout`, because a
timed-out request may already have been processed).
`Retry-After` is honoured on 429 and 503 up to `Resilience.RetryAfterCap` (60 s). The whole execution, retries included,
is bounded by a budget (attempt timeout × attempts, at most `Resilience.MaxExecutionBudget`, 5 min).

With `EnableIdempotencyKey`, every attempt of one execution carries the same `Idempotency-Key` header (pass your own with
`ExecutionRequest.IdempotencyKey` to make it stable across your own retries).

A circuit breaker per endpoint and tenant stops calls after repeated failures (`Resilience.CircuitBreaker`), and an
optional concurrency limit protects partner quotas (`Resilience.ConcurrencyLimit`).

What counts as success is configurable per subscription: `SuccessStatusCodes` (default any 2xx) and an optional
`SuccessConditionJson` evaluated against the response body, for APIs that answer `200` with an error inside.

## Event triggers

```csharp
await events.PublishAsync(new EventPublishRequest
{
    EventName = "Order.Created",
    Payload = """{"order":{"id":42,"total":150,"status":"paid"}}""",
});
```

Active triggers for the event (matched case-insensitively) run in `ExecutionOrder`; triggers sharing an order that are
all marked `RunInParallel` run concurrently, at most `Events.MaxDegreeOfParallelism` (4) at a time. A trigger's
`ConditionExpressionJson` decides whether it runs, and `TokenMappingsJson` copies payload fields into tokens:

```json
{ "and": [ { "path": "order.total", "op": "gt", "value": 100 },
           { "path": "order.status", "op": "in", "value": ["paid", "shipped"] } ] }
```

```json
{ "OrderId": "order.id" }
```

Operators: `eq`, `neq`, `in`, `notIn`, `gt`, `gte`, `lt`, `lte`, `contains`, `exists`; groups `and` and `or`. A missing
field makes a comparison false. One failing trigger never stops the others; the `TriggerDispatchResult` lists matched,
skipped (with the reason), executed and failed triggers. Payloads over 1 MB are rejected, and events published from
inside a dispatch (for example by an outcome handler) stop after a cascade depth of 5.

## Durable delivery with the outbox

`PublishAsync` runs the triggers inside the calling process, at most once: if the process stops mid-dispatch, the
call is lost. When a call must happen (payments, fulfilment, anything a partner must hear about), enqueue the event
in the outbox instead. The event is saved **in your own database transaction**, and a background worker delivers it
afterwards, retrying across restarts.

| | `PublishAsync` | Outbox `EnqueueAsync` |
|---|---|---|
| When triggers run | Now, in the caller | Shortly after commit, in a worker |
| Process crash | Calls in progress are lost | Delivered after restart |
| Your transaction rolls back | Calls may already have been sent | Nothing is sent |
| Result | `TriggerDispatchResult` | Message id; outcomes go to logs, handlers and metrics |

Set it up with the EF Core stores and opt in to the two outbox tables, then add a migration for them:

```csharp
builder.Services.AddDbContextFactory<DynamicApiDbContext>(o => o.UseSqlServer(connectionString).IncludeDynamicApiOutbox());
builder.Services.AddDynamicApiIntegration()
    .AddDynamicApiEntityFrameworkStores()
    .AddDynamicApiOutbox(o => o.DeadLetterPolicy = OutboxDeadLetterPolicy.Block);

// With your own context: in OnModelCreating, next to ApplyDynamicApiIntegrationConfigurations(...)
modelBuilder.ApplyDynamicApiOutboxConfigurations(this, schema: "integrations", tablePrefix: "dai_");
```

Start-up fails, naming the missing call, if the outbox is enabled but its tables are not in the model. Enqueue with the
same scoped context your code saves, so the event commits or rolls back with your changes:

```csharp
await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
db.Orders.Add(order);
await outbox.EnqueueAsync(new OutboxEnqueueRequest
{
    EventName = "Order.Created",
    Payload = JsonSerializer.Serialize(new { order = new { id = order.Id } }),
    PartitionKey = $"order-{order.Id}",       // optional: keeps this order's events in sequence
    IdempotencyKey = $"order-{order.Id}-created", // optional: defaults to the message id
}, cancellationToken);
await db.SaveChangesAsync(cancellationToken);  // the outbox does not save; your SaveChanges writes the event
await transaction.CommitAsync(cancellationToken);
```

The event is checked when you enqueue it (name, payload size and JSON, keys, tenant), so a bad event throws
`OutboxValidationException` and is never stored.

**Sensitive tokens are encrypted.** Tokens are stored with the message. The values of tokens listed in
`SensitiveTokens` are encrypted with ASP.NET Core Data Protection, bound to the tenant, so the outbox table never holds
them in plain text. Enqueuing sensitive tokens therefore needs `services.AddDataProtection()`, with a key ring that
every worker shares (persist it, for example `PersistKeysToDbContext` or a shared file share). A worker that cannot
decrypt a token dead-letters the delivery with `TokenResolution` without calling the partner; requeue it once the key
ring is fixed. Tokens render exactly as they would in a direct call (enums by name, dates in ISO format).

**At least once, not exactly once.** A delivery can be sent again, for example when a worker stops after the partner
answered but before the outcome was saved. Turn on `EnableIdempotencyKey` for subscriptions the outbox calls: every
attempt of a delivery, across retries and restarts, sends the same `Idempotency-Key`
(`{your key or the message id}:{trigger id}`), so partners that honour it apply the call once.

**Several workers.** Every instance of your app runs a worker; they share the work safely. A worker leases each
new message (to turn it into deliveries) and each delivery it takes for `LeaseDuration` (10 min); the others skip
them meanwhile. Start-up fails if the lease is not longer than one execution can take
(the execution budget, `Resilience.ExecutionBudget` or `MaxExecutionBudget`, plus `Hooks.HandlerTimeout`, plus 30 s),
because another worker could otherwise send a slow delivery a second time. If a worker crashes, its deliveries are
retried once their lease expires. Start-up also rejects outbox settings that cannot work, such as a zero
`PollingInterval`.

**Retries.** Each trigger becomes its own delivery and is retried on its own: timeouts, network errors, 408, 429 and
5xx are retried with exponential backoff and jitter (`RetryBaseDelay` 30 s up to `RetryMaxDelay` 1 h, `MaxAttempts`
10); other failures, such as 400 or a missing credential, are dead-lettered at once. Disable the subscription's own
retries (`MaxRetryCount = 0`) if you want only the outbox's.

**Ordering.** Messages with the same `PartitionKey` (within a tenant) are delivered in the order they were enqueued:
a later message waits until every delivery of earlier ones has finished. Messages without a key, or in other
partitions, are not held. With `DeadLetterPolicy.Block` (the default) a dead letter also holds its partition until you
requeue it, so later events never overtake a failed one; `Skip` lets the partition move on.

**Dead letters.** Fix the cause, then requeue through `IOutboxOperations`; the delivery keeps its idempotency key and
starts again with a fresh attempt count:

```csharp
await operations.RequeueAsync(new OutboxRequeueFilter { SubscriptionId = subscriptionId }, cancellationToken);
await operations.RequeueAsync(OutboxRequeueFilter.ForIds(deliveryId), cancellationToken);
```

If an event should never be sent (for example the order was cancelled), discard its dead letters instead. They are
marked `Discarded` with their last error kept, and they no longer hold their partition:

```csharp
await operations.DiscardAsync(OutboxRequeueFilter.ForIds(deliveryId), cancellationToken);
```

Completed messages are deleted after `Retention` (7 days) by a cleanup worker that runs every hour. Dead letters are
kept until they are requeued or discarded.

**Alerting.** Alert on these metrics (meter `DynamicApiIntegration`):

| Metric | Alert when |
|---|---|
| `dynamic_api.outbox.dead_lettered` (gauge) | above 0: deliveries need attention |
| `dynamic_api.outbox.blocked_partitions` (gauge) | above 0: a partition is stuck behind a dead letter |
| `dynamic_api.outbox.pending` (gauge) | keeps growing: workers are not keeping up |
| `dynamic_api.outbox.delivery.lag` (histogram, s) | high percentiles: time from enqueue to delivery |
| `dynamic_api.outbox.attempts`, `dead_letters`, `requeued`, `discarded`, `purged` (counters) | for dashboards |

The gauges are refreshed by the delivery worker every `StatisticsInterval` (30 s). Each attempt is traced as a
`dynamic_api.outbox.deliver` span linked to the trace of the request that enqueued the event.

## Outcome handlers

Implement `IApiOutcomeHandler` (either callback, or both) and register it with `AddOutcomeHandler<T>(key)`. The key is
matched, first match wins, against the subscription's `OutcomeHandlerKey`, its name, then `Endpoint:Subscription`, then
`*` if fallback handlers are enabled. Handlers run in their own DI scope with a time limit (`Hooks.HandlerTimeout`,
30 s); a handler that throws or times out is logged and recorded in the execution log, and never changes the result.
Contexts carry the status, redacted response headers, body, tokens (sensitive ones redacted), attempt count and whether
the failure is transient.

## Execution logs

Every execution that is not `Off` writes one `ApiExecutionLog` (a request whose tenant id is itself invalid is rejected without a record): mode, URL (with API keys and sensitive tokens
redacted), redacted headers and bodies, status, attempts with their timings, error category, hook errors, the
configuration version, correlation id, trigger and trace ids. If the log store fails, the error is logged and the
execution result is unaffected.

## Observability

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(DynamicApiTelemetry.ActivitySourceName))
    .WithMetrics(m => m.AddMeter(DynamicApiTelemetry.MeterName));
```

Spans: `dynamic_api.dispatch` › `dynamic_api.execute` › `dynamic_api.attempt` and `dynamic_api.hooks`, under your
current trace. Tags never contain URLs, header or token values, bodies, ids or correlation ids.

| Metric | Type | Counts |
| --- | --- | --- |
| `dynamic_api.executions` | counter | executions that sent a request |
| `dynamic_api.execution.duration` | histogram (s) | execution time, retries included |
| `dynamic_api.attempts` / `dynamic_api.retries` | counter | HTTP attempts, and retries scheduled |
| `dynamic_api.failures` | counter | failed executions, by `error.type` |
| `dynamic_api.executions.skipped` | counter | `Off` and `Shadow` executions, by `dynamic_api.mode` |
| `dynamic_api.trigger.matches` / `dynamic_api.trigger.skips` | counter | matched triggers, and skips by `dynamic_api.skip_reason` |
| `dynamic_api.hook.duration` / `dynamic_api.hook.errors` | histogram (s) / counter | outcome handler time and errors |
| `dynamic_api.circuit.state_changes` | counter | circuit transitions, by `dynamic_api.circuit_state` |
| `dynamic_api.log.write_failures` | counter | execution logs that could not be stored |

Tags: `dynamic_api.endpoint`, `dynamic_api.subscription`, `dynamic_api.event`, `dynamic_api.mode`,
`http.response.status_class`, `error.type`, `dynamic_api.skip_reason`, `dynamic_api.circuit_state`,
`dynamic_api.callback`, and `dynamic_api.tenant` when enabled. Spans also carry `http.response.status_code`,
`dynamic_api.attempt`, `dynamic_api.cascade_depth` and the tenant. Tag names are constants on `DynamicApiTelemetry.Tags`.

The library removes the HTTP client factory's request loggers from its own client, because they log request paths,
which can contain sensitive tokens. If you enable .NET's HTTP client tracing or metrics (for example
`AddHttpClientInstrumentation()`), those record the request URL themselves; on .NET 8 that can include the query string.
Filter or redact them in your telemetry pipeline if your subscriptions put secrets in URLs.

## Configuration write access is privileged

Whoever can write endpoints, subscriptions or triggers decides where your application sends data, and with which
credentials. Treat write access to these tables like write access to code:

- restrict it to administrators, and audit changes;
- use `OutboundSafety.AllowedHosts` to limit which partners can be called at all;
- keep credentials as secret references, so a database reader does not learn them;
- start new integrations in `Shadow` and review their logs before switching to `Live`.

## Troubleshooting

Results are returned, not thrown, so start with `ExecutionResult.ErrorCategory` and `ErrorMessage`, then the stored
execution log.

| Symptom | Cause | Fix |
| --- | --- | --- |
| `Configuration`: *Plain http to 'host' is not allowed* | Only `https` is called by default. | Use https, or `OutboundSafety.InsecureHttpHosts.Add("host")` for that host (development only for localhost). |
| `Configuration`: *The connection to 'host' was refused: it resolves only to blocked addresses* | The host resolves to a loopback, private, link-local or metadata address. | Allow the range explicitly: `OutboundSafety.AllowedInternalRanges.Add("10.20.0.0/16")`. The check runs when connecting, not when saving the endpoint. |
| A POST fails once and is not retried | POST and PATCH are retried only with an idempotency key. | Set `EnableIdempotencyKey` on the subscription (the validator warns about this). |
| `CircuitOpen`: *the request was not sent* | Repeated failures opened the endpoint's circuit. | Wait for `Resilience.CircuitBreaker.BreakDuration` (30 s), fix the partner side; keep outbox retry delays longer than the break. |
| `TokenResolution` | A `{{Token}}` has no value: not passed, not mapped from the payload, or the mapped field is missing. | Pass it in `Tokens`, or fix the trigger's `TokenMappingsJson`. |
| `Authentication` | A secret reference did not resolve (unknown `config:` key, missing `env:` variable, resolver returned null). | Check the reference and the secret store; literal credentials are refused unless `AllowPlainTextCredentials` is set. |
| `Timeout` after one attempt | Timeouts are not retried unless `RetryOnTimeout` is set, because the partner may have processed the request. | Turn on `RetryOnTimeout` together with an idempotency key, or raise the timeout. |
| A trigger does not run | Inactive trigger or subscription, a condition that is false or reads a missing field, or a different tenant. | `TriggerDispatchResult.Skipped` lists each skipped trigger with the reason. |
| Nothing reaches the partner, but the result is a success | The effective mode is `Shadow` or `Off` (subscription, endpoint, default, or the `MaxAllowedExecutionMode` cap). | Check `ExecutionResult.Mode` and the cap. |
| The app does not start | A setting or registration is missing or invalid, such as the context factory, the outbox tables, concurrency stamps, or a lease shorter than an execution can take. | The start-up message names the setting or call to add. |
| `DbUpdateConcurrencyException` when saving configuration | Someone else saved the row since it was loaded. | Reload and apply the change again; send the loaded `ConcurrencyStamp` back from admin APIs. |
| An outbox delivery stays dead-lettered and its partition is blocked | `DeadLetterPolicy.Block` holds later events of the same partition behind a failure. | Fix the cause and requeue, or discard it, through `IOutboxOperations`. |

## Building and testing from source

Requirements: the .NET 8 and .NET 10 SDKs. Docker is optional, for the SQL Server tests.

```shell
dotnet build -c Release            # warnings are treated as errors
dotnet test -c Release             # about 770 test cases on each target framework (50 need SQL Server)
```

- **SQL Server tests** start a `mcr.microsoft.com/mssql/server:2022-latest` container with Testcontainers. Without
  Docker they are skipped and say why; set `DYNAMICAPI_REQUIRE_SQLSERVER=1` (CI does) to make them fail instead.
  SQLite and in-memory stores run the same store contract tests everywhere.
- **Run one area:** `dotnet test -c Release --filter "FullyQualifiedName~Outbox"`.
- **The README quick start is compiled and run** by `QuickStartTests`; keep `tests/.../Docs/QuickStart.cs` and the
  block under `<!-- quickstart -->` identical.
- **CI** (`.github/workflows/ci.yml`) also checks that the core package does not depend on EF Core, that every spec
  scenario maps to a test, and that the packages are complete (README, icon, XML docs, symbols, SourceLink).

## Repository layout

| Path | Contents |
| --- | --- |
| `src/DynamicApiIntegration.Core` | The engine, templating, auth, resilience, triggers, outbox, logging and telemetry. |
| `src/DynamicApiIntegration.EntityFrameworkCore` | EF Core stores, mappings and concurrency stamps. |
| `tests/DynamicApiIntegration.Core.Tests` | Unit and integration tests against in-memory stores and a fake HTTP handler. |
| `tests/DynamicApiIntegration.EntityFrameworkCore.Tests` | Store, schema, concurrency and end-to-end tests on SQLite and SQL Server. |
| `tests/DynamicApiIntegration.Testing` | In-memory stores and the shared store contract test suites. |
| `samples/DemoSite` | The browser demo described above. |
| `openspec/specs` | The behaviour specification, one folder per capability. |
| `eng` | Release gate, package verification and the spec-to-test traceability check. |

## How changes are specified

Behaviour is specified in [OpenSpec](https://github.com/Fission-AI/OpenSpec) under `openspec/specs` (API execution,
token templating, event triggers, durable event delivery, outbound request safety, tenant isolation and more). A
change is proposed under `openspec/changes`, implemented together with its spec updates, and archived when done.

Every scenario in the specs must be covered by a test: `python3 -I eng/traceability.py` checks this (CI runs it) and
`--write` regenerates `eng/traceability.md`. Before opening a pull request, run the build, the tests,
`openspec validate --all --strict` and the traceability check.

## Releasing

Both packages are released together from a `v*` tag by `.github/workflows/release.yml`, which builds, runs every test
(SQL Server included), packs, verifies and pushes to NuGet.org. See [RELEASING.md](RELEASING.md) for the one-time setup,
dry runs and the steps.

## License

MIT
