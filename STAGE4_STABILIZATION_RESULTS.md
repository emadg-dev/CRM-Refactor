# Stage 4 Stabilization Verification

Date: 2026-12-24

## Scope

This verification covers the operational scenarios left open after the initial Webhook Delivery implementation. Tests ran against the isolated Docker Compose development database and RabbitMQ instance. Two independent Worker processes were used where noted.

## Results

| Scenario | Result | Evidence |
|---|---|---|
| Build | PASS | `dotnet build CRM.slnx --no-restore`; zero warnings and zero errors. |
| HTTP timeout and durable retry | PASS | With a 2-second HTTP timeout, a deliberately slow receiver caused a persisted retry. The delivery reached `Failed` after two configured attempts; `NextAttemptAt` and lease fields were cleared. Two receiver requests were observed, separated by the configured retry delay. |
| Multiple Worker delivery contention | PASS | Two Worker processes handled Activity 10025; Webhook reached `Done` with `AttemptCount = 1`. |
| Multiple Worker Outbox contention | PASS | A batch of ten Activities (10031-10040) was processed by two Worker processes. All ten Outbox rows received `PublishedAt`; all Notification and Webhook deliveries reached `Done`; each delivery channel had one attempt per Activity. |
| RabbitMQ outage and recovery | PASS | RabbitMQ was stopped while Activity 10027 was registered. Its Outbox row remained unpublished (`PublishedAt = NULL`, `AttemptCount = 0`). After RabbitMQ restarted and became healthy, the Outbox row was published and both delivery channels reached `Done`. |
| Worker crash during Webhook request | PASS | Worker was terminated after Activity 10028 acquired its Webhook lease and began an HTTP request. After restart, the in-flight delivery was recovered after lease expiry and retried. The two receiver requests were approximately one lease interval apart; the delivery then reached `Failed` at the configured two-attempt limit. |
| Outbox retention safety | PASS | With a one-day retention window, an old Published Outbox row for a fully completed Activity was deleted. Old Outbox rows associated with a `Pending` delivery and a `Failed` delivery were preserved. |

## Test Configuration

- `MaxAttempts = 2` for short verification cycles.
- `HttpTimeoutSeconds = 2`.
- `LeaseDurationSeconds = 15`.
- `RetryBaseDelaySeconds = 5` for timeout tests.
- `PollingIntervalSeconds = 1`.
- Retention verification used `RetentionPeriodDays = 1` and enabled cleanup temporarily.
- Webhook destinations used loopback HTTP URLs, consistent with the accepted tenant destination policy.

These are test-only overrides; they do not change the normal Compose configuration.

## Cleanup

- Test Activities 10023-10040 and their related Notification, ActivityDelivery and Outbox rows were removed after verification.
- Contact `LastActivityAt` was preserved if it already represented a later timestamp; otherwise it was restored to the latest remaining Activity timestamp.
- Tenant 1 Webhook settings were restored to `https://example.com/crm/activity-events` with delivery disabled.
- Temporary receiver scripts and logs were removed.
- Local API, Worker and receiver processes were stopped. The SQL Server and RabbitMQ containers were left running, as they were before the verification session.

## Remaining Verification

- This manual report predates the automated fault-injection coverage. Stage 6 later added a SQL Server test that injects a Notification insert failure, verifies transaction rollback, and verifies successful subsequent redelivery. Stage 8 adds independent database-scheduler recovery when RabbitMQ has moved the message to its error queue.
- The multi-Worker checks are integration smoke tests, not sustained high-load stress tests.
- No production database or production service was used.
