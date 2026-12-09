# observability Specification

## Purpose
Provides standard tracing and metrics so operators can see the volume, latency, failures, retries and circuit state of third-party integrations in their existing monitoring.

## Requirements

### Requirement: Tracing spans
The library SHALL emit spans, through the activity source `DynamicApiIntegration`, for event dispatch, subscription execution, each HTTP attempt and outcome-hook dispatch. Spans SHALL be tagged with the event name, endpoint name, subscription name, mode, status code and error category, and SHALL nest under the caller's current trace.

#### Scenario: Span hierarchy
- **WHEN** an event triggers one subscription that retries once
- **THEN** a dispatch span contains an execution span, which contains two attempt spans

### Requirement: Metrics
The library SHALL publish, through the meter `DynamicApiIntegration`: an execution count, an execution duration histogram, an attempt and retry count, a failure count by error category, a skipped-execution count by mode (counting `Off` and `Shadow` executions, since neither sends anything), a trigger match and skip count, an outcome-hook duration and error count, a circuit state change count, and a log-write failure count.

#### Scenario: Off-mode metric
- **WHEN** an `Off` execution occurs
- **THEN** the skipped-execution counter increments with the tag `mode=Off`

### Requirement: No sensitive data in telemetry
Telemetry tags SHALL NOT contain URLs, header values, token values, correlation ids, or request and response bodies.

#### Scenario: URL tag
- **WHEN** an execution span is recorded
- **THEN** it carries the endpoint and subscription names, but not the resolved URL query string

### Requirement: Bounded tag cardinality
Metric tags SHALL be limited to endpoint name, subscription name, event name, mode, status code class or code, error category, and three low-cardinality tags: trigger skip reason, circuit state, and hook callback (`success` or `failure`). The tenant id SHALL be a metric tag only when enabled (see `tenant-isolation`). Endpoint and subscription names SHALL become tags only after they are found in stored configuration. Ids and correlation values SHALL NOT be used as metric tags.

#### Scenario: Correlation id excluded
- **WHEN** metrics are recorded for an execution
- **THEN** no metric carries the correlation id as a tag

#### Scenario: Unknown name not tagged
- **WHEN** a caller executes an endpoint name that does not exist
- **THEN** that name does not appear as a metric tag
