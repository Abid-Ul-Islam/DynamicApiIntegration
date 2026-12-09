## ADDED Requirements

### Requirement: Sensitive tokens encrypted at rest
The values of caller tokens marked sensitive SHALL be stored in the outbox only in encrypted form, bound to the message's tenant, and decrypted when the delivery is attempted. Enqueuing a non-null sensitive token SHALL be rejected when no encryption is available. A delivery whose sensitive token cannot be decrypted SHALL fail with error category `TokenResolution` without calling the partner.

#### Scenario: Sensitive token stored encrypted
- **WHEN** an event is enqueued with token `Note` = `rush` marked sensitive
- **THEN** the stored message does not contain `rush`, and the delivery sends `rush` to the partner

#### Scenario: No encryption available
- **WHEN** an event with a sensitive token is enqueued and Data Protection is not registered
- **THEN** enqueue fails with error category `Configuration` and nothing is stored

#### Scenario: Token cannot be decrypted
- **WHEN** a worker with a different key ring attempts a delivery with a sensitive token
- **THEN** the delivery is dead-lettered with error category `TokenResolution` and nothing is sent

### Requirement: Tokens render as in a direct call
A caller token SHALL render the same text in a delivery from the outbox as it would in a direct execution, with or without a format specifier, for strings, numbers, booleans, enums, Guids, TimeSpans, dates and times.

#### Scenario: Enum and formatted Guid
- **WHEN** an event carries token `Mode` = `ExecutionMode.Shadow` and token `Id`, a Guid rendered as `{{Id:N}}`
- **THEN** the delivery renders `Shadow` and the 32-digit Guid, as a direct call does

### Requirement: Outbox settings validated at start-up
Start-up SHALL fail, naming each setting, when an outbox setting is out of range or when the lease is not longer than one execution can take (the execution budget plus the outcome handler timeout plus 30 seconds), so that a delivery still running is never claimed and sent by another worker. The default lease SHALL be 10 minutes.

#### Scenario: Lease shorter than an execution
- **WHEN** the lease is 2 minutes and the maximum execution budget is 5 minutes
- **THEN** start-up fails naming `Outbox.LeaseDuration`

#### Scenario: Zero polling interval
- **WHEN** the outbox polling interval is zero
- **THEN** start-up fails naming `Outbox.PollingInterval`
