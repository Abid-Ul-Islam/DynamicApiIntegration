## MODIFIED Requirements

### Requirement: Overall execution budget
Each execution SHALL have a total time budget covering all attempts and delays, configurable (default: the attempt timeout × (max retries + 1), at most 5 minutes). No attempt or delay SHALL start once it would exceed the budget.

#### Scenario: Budget exhausted
- **WHEN** the remaining budget is smaller than the next backoff delay
- **THEN** retries stop, and the result fails with error category `Timeout`

#### Scenario: Retry wait overruns the budget
- **WHEN** the wait before a retry takes longer than planned and ends after the budget has run out
- **THEN** no further attempt starts, and the result fails with error category `Timeout` and keeps the last attempt's outcome
