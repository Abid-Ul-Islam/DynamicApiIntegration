# request-authentication Specification

## Purpose
Defines how outbound requests are authenticated with the endpoint's configured scheme, and how credential values are kept out of plain-text storage by resolving them from an external secret source.

## Requirements

### Requirement: Bearer authentication
For auth type `Bearer`, the request SHALL carry `Authorization: Bearer <token>`.

#### Scenario: Bearer header set
- **WHEN** an endpoint with auth type `Bearer` and token `abc` is executed
- **THEN** the outbound request has header `Authorization: Bearer abc`

### Requirement: Basic authentication
For auth type `Basic`, the request SHALL carry `Authorization: Basic <base64(utf8(username:password))>`. A username containing `:` SHALL fail with error category `Authentication` and send nothing.

#### Scenario: Non-ASCII credentials
- **WHEN** an endpoint with username `jürgen` and password `p:ss` is executed
- **THEN** the header value is the Base64 of the UTF-8 bytes of `jürgen:p:ss`

#### Scenario: Username with a colon
- **WHEN** the resolved username is `a:b`
- **THEN** the execution fails with error category `Authentication`, and nothing is sent

### Requirement: API key in header
For auth type `ApiKeyHeader`, the request SHALL carry a header named by the configured key name, with the configured key value.

#### Scenario: Custom API key header
- **WHEN** an endpoint with key name `X-Api-Key` and value `k1` is executed
- **THEN** the outbound request has header `X-Api-Key: k1`

### Requirement: API key in query string
For auth type `ApiKeyQuery`, the configured key name and URL-encoded value SHALL be appended to the final query string, keeping any existing parameters.

#### Scenario: Existing query preserved
- **WHEN** a request to `/items?page=2` uses `ApiKeyQuery` with key `api_key` and value `a&b`
- **THEN** the final URL query is `page=2&api_key=a%26b`

### Requirement: Custom authentication handlers
A consumer-registered authentication handler for an auth type SHALL replace the built-in handler for that type.

#### Scenario: Custom bearer handler
- **WHEN** the consumer registers its own handler for `Bearer`
- **THEN** that handler is used for `Bearer` endpoints instead of the built-in one

### Requirement: No authentication
For auth type `None`, the library SHALL NOT add any credentials.

#### Scenario: None adds nothing
- **WHEN** an endpoint with auth type `None` is executed
- **THEN** the outbound request has no `Authorization` header and no auth query parameter

### Requirement: Missing credentials fail before sending
If the configured auth type needs a credential that is empty after resolution, execution SHALL fail with error category `Authentication` and no request SHALL be sent.

#### Scenario: Empty bearer token
- **WHEN** an endpoint with auth type `Bearer` resolves to an empty token
- **THEN** the result has `IsSuccess = false`, error category `Authentication`, and no request is sent

### Requirement: Secret resolution through a pluggable resolver
When an auth record is marked to resolve secrets through the resolver, each credential field SHALL be treated as a secret reference and resolved through the registered secret resolver on every execution, not stored as a literal.

#### Scenario: Secret reference resolved per execution
- **WHEN** the bearer token field is `kv://payments/stripe-token` and secret resolution is on
- **THEN** the resolver is called with that reference and its returned value is used as the token

#### Scenario: Rotated secret picked up
- **WHEN** the secret is rotated in the external store and the resolver's cache has expired
- **THEN** later executions use the new value without restarting the application

#### Scenario: Resolver failure
- **WHEN** the secret resolver throws
- **THEN** the execution fails with error category `Authentication`, no request is sent, and the secret reference (not a value) appears in the error

### Requirement: Default secret resolver
Unless the consumer registers its own, the library SHALL use a resolver that understands `env:NAME` (an environment variable) and `config:Key` (an application configuration value), and rejects any other reference. Resolving a secret with no resolver available SHALL be a `Configuration` error.

#### Scenario: Environment reference
- **WHEN** the bearer token is `env:PARTNER_TOKEN` and no custom resolver is registered
- **THEN** the token is read from the `PARTNER_TOKEN` environment variable

### Requirement: Encrypted secrets bound to the owning tenant
The shipped Data Protection secret resolver SHALL bind each encrypted secret to the tenant that owns the record. Ciphertext copied into another tenant's record SHALL NOT decrypt, and a shared endpoint's secret SHALL be decrypted with the shared owner's key rather than the requesting tenant's.

#### Scenario: Ciphertext copied across tenants
- **WHEN** Acme's encrypted bearer token is copied into Globex's auth record
- **THEN** Globex's execution fails with error category `Authentication` and no request is sent

### Requirement: Plain-text credentials refused by default
The library SHALL refuse to use literal credential values unless the consumer explicitly allows plain-text credentials, and SHALL log a warning at startup when that option is on.

#### Scenario: Literal token without opt-in
- **WHEN** an auth record holds a literal bearer token, secret resolution is off, and plain-text credentials are not allowed
- **THEN** execution fails with error category `Configuration` and no request is sent

#### Scenario: Literal token with opt-in
- **WHEN** plain-text credentials are explicitly allowed
- **THEN** the literal token is used, and a startup warning has been logged

### Requirement: Credentials never logged in clear
Resolved credential values SHALL NOT appear in execution logs, exception messages, telemetry tags or outcome contexts.

#### Scenario: Auth failure message
- **WHEN** a request fails with HTTP 401
- **THEN** neither the stored log nor the failure context contains the token, the password or the API key value
