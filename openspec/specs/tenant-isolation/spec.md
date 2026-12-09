# tenant-isolation Specification

## Purpose
Lets one deployment serve many customers (tenants) safely. Each tenant's events, credentials, outbound calls and logs are kept apart, while single-tenant applications can ignore tenancy completely.

## Requirements

### Requirement: Optional tenant id on configuration
Endpoints, subscriptions and triggers SHALL carry an optional tenant id. A null tenant id means the record is shared, which is also how a single-tenant application uses the library. Subscriptions and auth records SHALL belong to the same tenant as their endpoint.

#### Scenario: Single-tenant usage unchanged
- **WHEN** an application never sets a tenant id on configuration or requests
- **THEN** every feature behaves exactly as specified, with no tenant setup required

### Requirement: Tenant id format
A tenant id SHALL be a non-empty string of at most 64 characters with no control characters. Comparison SHALL be ordinal and case-sensitive.

#### Scenario: Invalid tenant id
- **WHEN** an execution request carries a tenant id containing a newline
- **THEN** it is rejected with error category `Configuration` before any lookup
- **AND** no log record is written, because the record could not be attributed to a tenant

### Requirement: Tenant supplied per call or from an ambient accessor
Execution requests and event publishes SHALL accept a tenant id. When none is given, the library SHALL use an optional consumer-registered tenant context accessor. An explicit tenant id SHALL win over the accessor.

#### Scenario: Ambient tenant
- **WHEN** the consumer registers an accessor that returns `acme` from the current HTTP request, and publishes without a tenant id
- **THEN** the event is dispatched for tenant `acme`

### Requirement: Lookups are scoped to the tenant
Every configuration lookup for a request with tenant T SHALL return only records with tenant T. Shared records SHALL be included only when shared configuration is enabled (default off). A request with no tenant SHALL see only shared records.

#### Scenario: Event does not cross tenants
- **WHEN** Acme and Globex each have an active trigger for `Order.Created`, and the event is published for tenant `acme`
- **THEN** only Acme's trigger runs, and nothing is sent using Globex's endpoint or credentials

#### Scenario: Tenant request cannot see other tenant's endpoint by name
- **WHEN** tenant `acme` executes endpoint `Stripe` and only Globex has an endpoint named `Stripe`
- **THEN** the result fails with error category `Configuration` and reports the endpoint as not found

#### Scenario: Untenanted request ignores tenant records
- **WHEN** a request without a tenant publishes `Order.Created` and only tenant-scoped triggers exist
- **THEN** no trigger runs

### Requirement: Shared configuration is opt-in
When shared configuration is enabled, a tenant-scoped request SHALL also match shared triggers and endpoints. If both a tenant-scoped and a shared endpoint have the same name, the tenant-scoped one SHALL be used.

#### Scenario: Global integration for all tenants
- **WHEN** sharing is enabled and a shared trigger on `Order.Created` posts to an internal analytics endpoint
- **THEN** it runs for events of every tenant, with `{{TenantId}}` available as a token

#### Scenario: Tenant override of shared endpoint
- **WHEN** sharing is enabled, and both a shared endpoint `Stripe` and Acme's endpoint `Stripe` exist
- **THEN** Acme's requests use Acme's endpoint

### Requirement: Cross-tenant references rejected
Configuration validation SHALL reject a subscription whose tenant differs from its endpoint's tenant. It SHALL also reject a trigger whose tenant differs from its subscription's tenant, unless the subscription is shared and sharing is enabled.

#### Scenario: Trigger pointing at another tenant's subscription
- **WHEN** an Acme trigger targets a Globex subscription
- **THEN** validation fails, and the trigger is never dispatched

### Requirement: Execution by id is tenant-checked
Executing a subscription by id SHALL fail as not found when the subscription's tenant does not match the request's tenant, unless it is a shared record and sharing is enabled. The error SHALL NOT reveal that the id exists in another tenant.

#### Scenario: Guessing another tenant's subscription id
- **WHEN** tenant `acme` executes a subscription id that belongs to Globex
- **THEN** the result is `Configuration` with the same message as for an id that does not exist

### Requirement: Endpoint names unique per tenant
Endpoint names SHALL be unique per tenant (the shared scope counts as one tenant). Different tenants MAY use the same endpoint name.

#### Scenario: Same name in two tenants
- **WHEN** Acme and Globex each create an endpoint named `Stripe`
- **THEN** both are accepted

### Requirement: Tenant propagated through execution
The resolved tenant id SHALL be: available as the `{{TenantId}}` token; passed to secret and token resolvers; included in outcome contexts; and recorded on execution log records.

#### Scenario: Tenant-specific secret
- **WHEN** a secret reference is resolved for tenant `acme`
- **THEN** the secret resolver receives the tenant id `acme` with the reference

### Requirement: Resilience state partitioned by tenant
Circuit breaker state, concurrency limits and configuration cache entries SHALL be kept separately per tenant and endpoint, so one tenant's failures or load cannot block another tenant.

#### Scenario: One tenant's partner is down
- **WHEN** the circuit opens for Acme's use of a shared endpoint
- **THEN** Globex's calls through the same shared endpoint still go out

### Requirement: Tenant telemetry tag is opt-in
The tenant id SHALL be added as a metric tag only when the consumer enables it, to limit tag cardinality. Spans MAY always carry it.

#### Scenario: Default metrics
- **WHEN** tenant tagging is not enabled
- **THEN** no metric carries a tenant tag
