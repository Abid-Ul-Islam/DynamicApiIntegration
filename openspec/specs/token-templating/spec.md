# token-templating Specification

## Purpose
Defines how `{{Token}}` placeholders in relative paths, query templates, payload templates and header values are resolved, formatted and safely escaped for the context they appear in.

## Requirements

### Requirement: Placeholder syntax
Templates SHALL support `{{Name}}`, dotted nested paths such as `{{Customer.Address.PostalCode}}`, indexers such as `{{Items[0].Sku}}`, and format specifiers such as `{{CreatedDate:yyyy-MM-dd}}` or `{{Amount:F2}}`, formatted with the invariant culture.

#### Scenario: Nested path with format
- **WHEN** the tokens contain `Order.Total = 12.5` and the template is `{{Order.Total:F2}}`
- **THEN** the rendered output is `12.50`

### Requirement: Token sources and precedence
Token values SHALL come from, in increasing precedence: registered dynamic token resolvers, tokens mapped from a trigger's event payload, and tokens supplied by the caller.

#### Scenario: Caller value wins
- **WHEN** a dynamic resolver supplies `TenantId = a` and the caller supplies `TenantId = b`
- **THEN** `{{TenantId}}` renders as `b`

### Requirement: Built-in tokens
The tokens `TenantId` and `CorrelationId` SHALL always be available. They rank below caller tokens, and tokens mapped from an event payload SHALL NOT override them.

#### Scenario: Correlation id token
- **WHEN** a payload template uses `{{CorrelationId}}` and the caller supplies none
- **THEN** it renders as the execution's correlation id

### Requirement: Dynamic resolver behavior
Dynamic resolvers SHALL be called only for tokens no other source supplied. When two resolvers supply the same token, the one registered later SHALL win. A resolver failure SHALL produce error category `TokenResolution`, while caller cancellation still cancels. A token marked sensitive by any source SHALL stay sensitive.

#### Scenario: Resolver not called for supplied token
- **WHEN** the caller supplies `OrderId` and a resolver could also supply it
- **THEN** the resolver is not asked for `OrderId`

#### Scenario: Resolver failure
- **WHEN** a resolver throws while resolving a token
- **THEN** execution fails with error category `TokenResolution` and no request is sent

### Requirement: Context-aware escaping
Substituted values SHALL be escaped for where they appear: JSON string escaping inside JSON payloads, percent-encoding of a single path segment in relative paths (so `/`, `?`, `#`, `..` and `@` cannot change the URL structure; a value that is exactly `.` or `..` SHALL be rejected), query encoding in query templates, XML escaping in XML payloads, and header validation in header values.

#### Scenario: Path traversal neutralized
- **WHEN** `/orders/{{OrderId}}` is rendered with `OrderId = ../admin?x=1`
- **THEN** the rendered path is `/orders/..%2Fadmin%3Fx%3D1`

#### Scenario: JSON quote escaped
- **WHEN** the payload `{"name":"{{Name}}"}` is rendered with `Name = a"b`
- **THEN** the payload is valid JSON with name `a"b`

### Requirement: Single-pass rendering
Rendering SHALL be single-pass: placeholder syntax that appears inside a substituted value SHALL be output literally and SHALL NOT be evaluated.

#### Scenario: Value containing a placeholder
- **WHEN** `{{Comment}}` resolves to `{{ApiSecret}}`
- **THEN** the output contains the literal text `{{ApiSecret}}`, and no secret is substituted

### Requirement: Missing token behavior
Unresolved tokens SHALL be handled according to the configured behavior: `Throw` (default) fails with error category `TokenResolution`, listing every unresolved name, before any request is sent; `LeaveAsIs` keeps the placeholder; `ReplaceWithEmpty` substitutes an empty string, except in a bare JSON value position, where it substitutes `null` so the payload stays valid JSON.

#### Scenario: Throw lists all missing tokens
- **WHEN** a template references `{{A}}` and `{{B}}`, neither is resolved, and the behavior is `Throw`
- **THEN** execution fails with error category `TokenResolution`, the error lists both `A` and `B`, and no request is sent

### Requirement: Null values
A token that resolves to null SHALL render as JSON `null` when it is the whole JSON value position, and as an empty string in every other context.

#### Scenario: Null in JSON value position
- **WHEN** the payload `{"note": {{Note}}}` is rendered with `Note = null`
- **THEN** the payload is `{"note": null}`

### Requirement: Format errors surfaced clearly
An invalid format specifier SHALL fail with error category `TokenResolution`, naming the token and the specifier.

#### Scenario: Bad format specifier
- **WHEN** `{{Amount:Q9}}` is rendered for a numeric token
- **THEN** execution fails, and the error names `Amount` and `Q9`

### Requirement: Rendering limits
Rendering SHALL enforce configurable limits on the size of the rendered output (default 1 MB) and on nested path depth (default 16), and SHALL fail with error category `TokenResolution` when a limit is exceeded.

#### Scenario: Oversized payload
- **WHEN** rendering produces more than the configured maximum size
- **THEN** execution fails before sending

### Requirement: Sensitive tokens
Tokens SHALL be markable as sensitive, either by the caller or by a resolver. Their values SHALL be replaced with `[REDACTED]` wherever they appear in logs and outcome contexts, including inside resolved URLs and payloads; a redacted JSON payload SHALL remain valid JSON.

#### Scenario: Sensitive path token
- **WHEN** `/customers/{{Ssn}}` is rendered with `Ssn` marked sensitive
- **THEN** the stored resolved URL shows the segment as redacted
