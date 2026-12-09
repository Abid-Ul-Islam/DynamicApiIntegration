# integration-configuration Specification

## Purpose
Defines the stored configuration that describes third-party integrations (endpoints, their authentication, the operations called on them and the events that trigger those operations), the rules that make a configuration valid, and the storage-agnostic contracts used to read it.

## Requirements

### Requirement: Endpoint definition
The library SHALL represent each third-party service as an endpoint with an optional tenant id, a name unique within its tenant, an absolute base URL, a default timeout greater than zero, a default execution mode (default `Live`), an active flag, an optional description, optional consumer metadata, and creation and update timestamps.

#### Scenario: Endpoint names are unique
- **WHEN** two endpoints in the same tenant are stored with the same name, compared case-insensitively
- **THEN** the second write is rejected with a configuration validation error

#### Scenario: Invalid timeout rejected
- **WHEN** an endpoint is validated with a default timeout of 0 or less
- **THEN** validation fails and names the timeout field

### Requirement: One authentication record per endpoint
Each endpoint SHALL have at most one authentication record. A missing record SHALL be treated as auth type `None`, unless the consumer has configured missing auth to be an error.

#### Scenario: Duplicate auth record rejected
- **WHEN** a second authentication record is written for an endpoint that already has one
- **THEN** the write is rejected

#### Scenario: Missing auth defaults to None
- **WHEN** an endpoint with no authentication record is executed and missing auth is not configured as an error
- **THEN** the request is sent with no credentials

#### Scenario: Missing auth configured as error
- **WHEN** an endpoint with no authentication record is executed and missing auth is configured as an error
- **THEN** the execution fails with error category `Configuration` and no request is sent

### Requirement: Subscription definition
A subscription SHALL describe one operation on an endpoint: a name unique within its endpoint, a relative path template, an HTTP method (GET, POST, PUT, PATCH, DELETE), optional query and payload templates, a content type (default `application/json`), optional extra headers, an optional execution mode override, an optional timeout override, a retry policy, an optional outcome handler key, and an active flag.

#### Scenario: Subscription name unique per endpoint
- **WHEN** two subscriptions under the same endpoint share a name
- **THEN** the second write is rejected

#### Scenario: Same subscription name under different endpoints
- **WHEN** two different endpoints each have a subscription named `Sync`
- **THEN** both subscriptions are accepted

### Requirement: Trigger definition
A trigger SHALL map an event name to exactly one target subscription, with an optional condition expression, optional token mappings, an execution order (default 0), a parallel-execution hint, an active flag and an optional description.

#### Scenario: Several triggers for one event
- **WHEN** three active triggers are configured with event name `Order.Created`
- **THEN** all three are returned when the active triggers for `Order.Created` are queried, ordered by execution order

### Requirement: Configuration validation on write
The library SHALL expose a validator that consumers and stores can run before persisting configuration. It SHALL reject malformed JSON in header, condition and token-mapping fields; non-absolute or non-HTTP(S) base URLs; status-code lists that cannot be parsed; negative retry counts or delays; and header names or values that contain control characters.

#### Scenario: Malformed extra headers JSON
- **WHEN** a subscription with extra headers JSON `[{"Name": "X-A"` is validated
- **THEN** validation fails, identifying the subscription and the extra headers field

#### Scenario: Bad retry status code list
- **WHEN** a subscription with retry status codes `"500,abc"` is validated
- **THEN** validation fails and names the invalid entry `abc`

#### Scenario: Valid configuration passes
- **WHEN** a well-formed endpoint, auth record, subscription and trigger are validated
- **THEN** validation returns no errors

### Requirement: Validation of auth records and headers
The validator SHALL also reject: an auth record without a credential field its auth type needs; a literal Basic username containing `:`; and invalid header names, whether in extra headers, the API key header or the idempotency header.

#### Scenario: Missing credential field
- **WHEN** an auth record of type `Bearer` has no bearer token
- **THEN** validation fails, naming the `BearerToken` field

### Requirement: Validation of subscriptions and triggers
The validator SHALL also reject: a missing relative path; unknown enum values; status codes outside 100–599 or an empty success code list; malformed placeholders in any template; and token mappings that are not an object of non-empty paths. Retries configured for POST or PATCH without an idempotency key SHALL be a warning, not an error.

#### Scenario: Malformed placeholder
- **WHEN** a relative path contains `{{Order Id}}`
- **THEN** validation fails, naming the field

#### Scenario: POST retries without idempotency key
- **WHEN** a POST subscription sets 3 retries and no idempotency key
- **THEN** validation passes with a warning, and the subscription is not retried

### Requirement: Configuration validated again at execution time
The execution path SHALL validate the configuration it is about to use, and SHALL fail with error category `Configuration` before any network activity if that configuration is invalid. This covers data written without going through the validator.

#### Scenario: Invalid stored data
- **WHEN** a subscription whose payload template is valid but whose retry status codes are unparseable is executed in `Live` mode
- **THEN** the result has `IsSuccess = false` with error category `Configuration`, and no HTTP request is sent

### Requirement: Storage-agnostic, asynchronous store contracts
Configuration and logs SHALL be read and written only through asynchronous store contracts that accept a tenant scope and a cancellation token. These are: endpoint lookup by id, by name, and paged listing with an active filter; auth lookup by endpoint; subscription lookup by id, by endpoint and name, and active subscriptions by endpoint; trigger lookup by id, active triggers by event name in execution order, and triggers by subscription; and an execution log write.

#### Scenario: Custom store implementation
- **WHEN** a consumer registers its own store implementations and no EF Core package is referenced
- **THEN** all execution and trigger features work, using only those stores

#### Scenario: Cancellation honored by stores
- **WHEN** the caller's cancellation token is cancelled during a store lookup
- **THEN** the operation ends with `OperationCanceledException` and no request is sent

### Requirement: Inactive configuration is not executed
An endpoint or subscription whose active flag is false SHALL NOT be executed. Such an execution SHALL fail fast with error category `Configuration`.

#### Scenario: Inactive endpoint
- **WHEN** a subscription under an inactive endpoint is executed
- **THEN** the result has `IsSuccess = false`, error category `Configuration`, and no HTTP request is sent

#### Scenario: Unknown subscription
- **WHEN** execution is requested for an endpoint name and subscription name that do not exist
- **THEN** the result has `IsSuccess = false` and error category `Configuration`

### Requirement: Configuration caching with bounded staleness
The library SHALL support caching configuration lookups for a configurable time-to-live (TTL), default 30 seconds, and SHALL expose a way to invalidate the cache explicitly. A deactivation SHALL take effect no later than the TTL after it is written.

#### Scenario: Kill switch propagates within TTL
- **WHEN** an endpoint is deactivated and the cache TTL is 30 seconds
- **THEN** executions started more than 30 seconds after the change are rejected as inactive

#### Scenario: Explicit invalidation
- **WHEN** the consumer invalidates the cache after changing a subscription
- **THEN** the next execution uses the changed subscription

### Requirement: Cache entries and invalidation
The cache SHALL be on by default and MAY be turned off; a TTL of zero also disables it. Entries SHALL be kept per tenant, and name lookups SHALL share an entry regardless of case. Invalidating a tenant SHALL leave other tenants' entries; invalidating shared configuration SHALL drop the entries of every tenant that sees it.

#### Scenario: Invalidating one tenant
- **WHEN** the cache for tenant `acme` is invalidated
- **THEN** tenant `globex` keeps its cached entries

### Requirement: What the cache does not keep
Not-found results SHALL NOT be cached, nor results loaded while an invalidation ran. At most a configurable number of entries (default 10,000) SHALL be kept; when full, new results SHALL NOT be cached.

#### Scenario: Not-found result not cached
- **WHEN** a lookup finds nothing and the endpoint is created a moment later
- **THEN** the next lookup finds it, without waiting for the TTL

#### Scenario: Cache full
- **WHEN** the cache holds its maximum number of entries
- **THEN** further lookups read the store every time until entries expire

### Requirement: Startup checks
When the host starts, the library SHALL check its settings and fail start-up with one message that names every invalid setting. It SHALL also fail if any of the five stores is not registered, saying how to register one. It SHALL log a warning at start for each relaxed security setting that is on: plain-text credentials, auth header override, plain http for all hosts, and runtime mode override.

#### Scenario: Invalid settings
- **WHEN** the handler timeout is zero and the maximum parallelism is 0
- **THEN** start-up fails with a message naming both settings

#### Scenario: Missing store
- **WHEN** the library is added without any store
- **THEN** start-up fails with a message naming the missing store and the method that registers one

#### Scenario: Relaxed setting warned
- **WHEN** plain http is allowed for all hosts
- **THEN** a warning naming that setting is logged at start-up
