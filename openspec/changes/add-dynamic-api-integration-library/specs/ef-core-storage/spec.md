# Spec Delta

## Purpose

Provides an optional EF Core persistence package for the integration configuration and execution logs. It can run as a dedicated context or be embedded in the consumer's existing `DbContext` and migrations.

## ADDED Requirements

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

### Requirement: Indexes for log queries
The execution log table SHALL have indexes on execution time, correlation id, subscription id plus execution time, and tenant id plus execution time.

#### Scenario: Retention query uses index
- **WHEN** logs older than a given date are queried
- **THEN** the execution-time index supports the query

### Requirement: Optimistic concurrency
Endpoints, auth records, subscriptions and triggers SHALL carry a concurrency token. A conflicting update SHALL be rejected rather than overwrite the other change silently.

#### Scenario: Concurrent edits
- **WHEN** two admins load the same subscription and both save changes
- **THEN** the second save fails with a concurrency conflict

### Requirement: Embeddable or standalone context
The package SHALL provide a standalone context, and a model-builder extension that applies all mappings to the consumer's own context, with an optional schema name and table prefix.

#### Scenario: Embedded with prefix
- **WHEN** a consumer applies the configurations with schema `integrations` and prefix `dai_`
- **THEN** the generated migration creates tables such as `integrations.dai_Endpoints`

### Requirement: Read paths are non-tracking
Store read operations SHALL use non-tracking queries and SHALL honor cancellation tokens.

#### Scenario: Lookup does not track
- **WHEN** an endpoint is read through the store
- **THEN** the context's change tracker does not contain that entity

### Requirement: Provider portability
Mappings SHALL work on SQL Server, PostgreSQL and SQLite. JSON-bearing columns SHALL be stored as text, and provider-specific column types SHALL NOT be required.

#### Scenario: SQLite tests
- **WHEN** the EF test suite runs against SQLite
- **THEN** all store contract tests pass
