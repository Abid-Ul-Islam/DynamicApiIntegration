# ef-core-storage Specification

## Purpose
Provides an optional EF Core persistence package for the integration configuration and execution logs. It can run as a dedicated context or be embedded in the consumer's existing `DbContext` and migrations.

## Requirements

### Requirement: Separate optional package
EF Core persistence SHALL ship in a separate package. The core package SHALL NOT depend on EF Core.

#### Scenario: Core without EF
- **WHEN** a consumer references only the core package
- **THEN** no EF Core assemblies are pulled in transitively

### Requirement: Relational constraints enforced
The schema SHALL enforce: endpoint name unique per tenant, with a null tenant counted as one scope on every provider; a unique index on the auth record's endpoint id (1:1); subscription name unique per endpoint; foreign keys from auth to endpoint, from subscription to endpoint and from trigger to subscription; and an index on tenant id, trigger event name, active flag and execution order.

#### Scenario: Duplicate auth via database
- **WHEN** two auth records with the same endpoint id are saved
- **THEN** the database rejects the second with a unique constraint violation

#### Scenario: Duplicate shared endpoint name
- **WHEN** two endpoints with a null tenant and the same name are saved
- **THEN** the database rejects the second with a unique constraint violation

### Requirement: Delete rules
Deleting an endpoint SHALL delete its auth record. Deleting an endpoint that still has subscriptions, or a subscription that still has triggers, SHALL be refused, so configuration is never removed silently.

#### Scenario: Endpoint with subscriptions cannot be deleted
- **WHEN** an endpoint that still has a subscription is deleted
- **THEN** the database rejects the delete, and the endpoint and subscription remain

#### Scenario: Auth record removed with its endpoint
- **WHEN** an endpoint without subscriptions is deleted
- **THEN** its auth record is deleted with it

### Requirement: Enums stored as strings
Enum columns SHALL be stored as their names, so stored data stays readable and reordering enum members cannot change its meaning.

#### Scenario: Readable mode column
- **WHEN** an endpoint with execution mode `Shadow` is saved
- **THEN** its mode column holds the text `Shadow`

### Requirement: Indexes for log queries
The execution log table SHALL have indexes on execution time, correlation id, subscription id plus execution time, and tenant id plus execution time.

#### Scenario: Retention query uses index
- **WHEN** logs older than a given date are queried
- **THEN** the execution-time index supports the query

### Requirement: Optimistic concurrency
Endpoints, auth records, subscriptions and triggers SHALL carry a concurrency token, exposed on the model as `ConcurrencyStamp` so that callers outside EF can send back the value they loaded. The stamp SHALL be set when a record is added and renewed on every update. A conflicting update SHALL be rejected rather than overwrite the other change silently. A context that maps the entities without the stamp interceptor SHALL fail at startup.

#### Scenario: Concurrent edits
- **WHEN** two admins load the same subscription and both save changes
- **THEN** the second save fails with a concurrency conflict

#### Scenario: Disconnected update from a stale copy
- **WHEN** an update is attached with the concurrency stamp from before another admin's save
- **THEN** the save fails with a concurrency conflict

#### Scenario: Interceptor missing
- **WHEN** a consumer context applies the mappings but does not add the concurrency stamp interceptor
- **THEN** application startup fails with a message naming `AddDynamicApiConcurrencyStamps()`

### Requirement: Embeddable or standalone context
The package SHALL provide a standalone context, and a model-builder extension that applies all mappings to the consumer's own context, with an optional schema name and table prefix. The extension SHALL take the consumer's context so that the mappings can apply provider-specific rules.

#### Scenario: Embedded with prefix
- **WHEN** a consumer calls `ApplyDynamicApiIntegrationConfigurations(this, "integrations", "dai_")`
- **THEN** the generated migration creates tables such as `integrations.dai_Endpoints`

#### Scenario: Mappings missing
- **WHEN** the EF stores are registered for a context that does not apply the mappings
- **THEN** application startup fails with a message naming `ApplyDynamicApiIntegrationConfigurations(this)`

### Requirement: Read paths are non-tracking
Store read operations SHALL use non-tracking queries and SHALL honor cancellation tokens.

#### Scenario: Lookup does not track
- **WHEN** an endpoint is read through the store
- **THEN** the context's change tracker does not contain that entity

### Requirement: Short-lived context per store call
The EF stores SHALL create a short-lived context from the consumer's registered context factory for each call, and SHALL NOT use a shared scoped context. Registering the stores without a context factory SHALL fail at startup.

#### Scenario: Log write does not save application changes
- **WHEN** the application has unsaved changes in its own scoped context and an execution writes its log record
- **THEN** only the log record is saved

#### Scenario: Context factory missing
- **WHEN** the EF stores are registered and the context is registered with `AddDbContext` but not `AddDbContextFactory`
- **THEN** application startup fails with a message naming `AddDbContextFactory`

### Requirement: Provider portability
Mappings SHALL work on SQL Server, PostgreSQL and SQLite. JSON-bearing columns SHALL be stored as text, and provider-specific column types SHALL NOT be required. Endpoint, subscription and event names SHALL compare case-insensitively on SQL Server and SQLite; on other providers the database collation decides, and this SHALL be documented. Tenant ids SHALL compare exactly (ordinal) on every provider.

#### Scenario: SQLite tests
- **WHEN** the EF test suite runs against SQLite
- **THEN** all store contract tests pass

#### Scenario: Tenant ids differing only in case
- **WHEN** tenants `Acme` and `acme` each have an endpoint, on SQL Server
- **THEN** each tenant's lookups return only its own endpoint
