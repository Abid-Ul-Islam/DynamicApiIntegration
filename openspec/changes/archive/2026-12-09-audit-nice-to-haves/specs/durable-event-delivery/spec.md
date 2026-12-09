## ADDED Requirements

### Requirement: Expansion claimed by one worker
A worker SHALL claim a pending message, for a lease, before resolving its triggers. Other workers SHALL NOT expand a message while its claim holds. When the claim expires before the message is expanded, another worker SHALL be able to claim it.

#### Scenario: Concurrent claims
- **WHEN** four workers claim pending messages at the same time and one message is pending
- **THEN** exactly one worker receives the message

#### Scenario: Claiming worker stops
- **WHEN** the worker that claimed a message stops before expanding it
- **THEN** another worker claims the message once the lease has expired
