# Outbox, Delivery, Retry and Legacy Migration

## Outbox, Delivery and Retention Decisions

| Topic | Decision | Rationale |
|---|---|---|
| Message selection | `UPDLOCK` + `READPAST` + `ROWLOCK` and LeaseToken | Prevents concurrent claims and enables recovery after a crash |
| Publication marker | Set PublishedAt after Publisher Confirm | Avoids marking a message as published before the Broker confirms it |
| Broker integration | MassTransit RabbitMQ transport | Keeps transport configuration and publishing abstraction in the Worker |
| Event topology | Durable topic exchange `activity.events`, routing key `activity.created` | Supports independent Notification and Webhook queues |
| Notification recovery | Database scheduler reads the published Outbox payload | Recovers Pending rows even after RabbitMQ moves the original message to its error queue |
| Webhook retry | Five total HTTP attempts with persisted backoff and leases | Survives Worker restarts without a delayed-message plugin |
| Missing Webhook endpoint | Terminal Skipped status | No HTTP attempt is required and this is not a delivery failure |
| Outbox cleanup | Only old Published messages with no unresolved Pending/Failed delivery | Preserves recovery payloads and unresolved failures |

## Outbox Publisher

The .NET Worker polls Outbox messages only when `Outbox:PublishingEnabled` is true.

1. Atomically claim a bounded batch in SQL Server using `UPDLOCK`, `READPAST` and `ROWLOCK`.
2. Assign a batch LeaseToken and LeaseUntil timestamp.
3. Load only rows carrying that token, bypassing Tenant query filters because this is a system-wide operation.
4. Renew each row's lease before publishing and periodically while waiting for Broker confirmation; cancel publication if the lease is lost.
5. Publish the typed `ActivityCreatedV1` contract and wait for RabbitMQ Publisher Confirmation. Only then set PublishedAt and release the lease if the token still matches.
6. On failure, increment AttemptCount, store LastError, schedule retry and release the token.
7. A stopped Publisher's rows become claimable again after LeaseUntil expires.

The Worker uses a durable topic exchange named `activity.events` and routing key `activity.created`. The Outbox row's EventId is authoritative when reading legacy payloads. A crash after Broker confirmation but before saving PublishedAt may cause republishing; Consumers must be idempotent.

## RabbitMQ Topology and Startup Readiness

The durable `activity-notifications` and `activity-webhooks` queues are declared and bound by MassTransit Consumers. The Worker configures `MassTransitHostOptions.WaitUntilStarted = true` and a 30-second start timeout. Outbox publishing and retry hosted services therefore do not start before the bus connects and declares its topology.

Docker Compose enables Outbox publishing after the durable queue topology is part of the Worker deployment. Outbox cleanup remains disabled by default until the retention period is approved.

## Notification Consumer and Database Recovery

The Notification Consumer delegates to `NotificationDeliveryProcessor`. The Worker also runs `NotificationRetryService`, which scans Pending Notification deliveries whose event is published (or whose persisted retry time is due), loads the original Outbox payload and invokes the same processor directly.

The processor:

1. Verifies that the Activity exists and its TenantId matches the event.
2. Uses a conditional Pending-to-Done SQL update as the concurrency gate.
3. Increments the committed attempt count and sets LastAttemptAt/CompletedAt.
4. Inserts Notification only when one does not already exist.
5. Commits the Delivery transition and Notification insert in one transaction.

A duplicate Consumer and scheduler execution is safe: only one Pending-to-Done transition succeeds. If the transaction fails, it rolls back and the row remains Pending. The scheduler retries after its next poll, even if RabbitMQ has already moved the original message to its error queue. Invalid or inconsistent Outbox payloads become Failed for investigation. The scheduler uses a filtered index on Pending Notification deliveries.

## Webhook Consumer and Retry

- Check the Webhook channel Delivery before sending; do not resend when it is already Done.
- Send the X-Event-Id header and a bounded HTTP timeout; redirects are disabled.
- Transient failures persist NextAttemptAt and use exponential backoff (default delays: 1, 2, 4 and 8 minutes).
- HTTP 429 and 408 honor Retry-After when it is longer than the calculated delay.
- HTTP 5xx, 408, 429, network errors and timeouts are retried; other HTTP 4xx responses are permanent failures.
- The maximum is five total attempts, including the initial request. After the fifth unsuccessful attempt, status becomes Failed.
- WebhookRetryService polls due rows and recovers attempts whose LeaseUntil expired after a process crash.
- LeaseToken and LeaseUntil serialize competing Consumers and retry Workers.
- A missing or disabled endpoint transitions to Skipped. No network request is made and AttemptCount is not incremented.

## Outbox Retention and Cleanup

- Initial default retention is 30 days; this is an implementation default and requires operational/business approval.
- Cleanup is controlled by `Outbox:CleanupEnabled` and is disabled by default in Docker Compose.
- Only Published messages older than the retention period are eligible for deletion.
- Pending and Failed deliveries must preserve their Outbox payload. Done and Skipped are terminal.
- Cleanup is batch-based and reports deleted counts.

## Legacy Record Backfill

Create two Delivery rows for each legacy Activity:

- Legacy flag equals 1: status Done.
- Legacy flag equals 0: status LegacyUnknown.

LegacyUnknown must not be sent automatically. `BackfillActivityDeliveries.sql` is batched and checkpointed. Reusing a RunId resumes an interrupted scan. Every apply execution also reconciles existing LegacyUnknown rows to Done when the corresponding legacy success flag has since become true, even if that RunId is already complete. Use a new RunId when a fresh full scan is required to discover Activities added after an earlier checkpoint. Stop legacy dispatchers before starting the new Worker; the two dispatcher implementations do not share delivery leases.

Use `ResolveLegacyActivityDeliveries.sql` only for an explicitly reviewed MarkDone or Resend decision. Resend creates a new Outbox event identifier and is audited.

## Recovery and Monitoring

Monitor the count and age of unpublished Outbox messages, Pending deliveries by channel, expired leases, Failed and Skipped deliveries, Webhook attempts, Notification retry recoveries, LegacyUnknown rows and Outbox cleanup counts.

## Essential Tests

- Two Publishers must not claim the same message concurrently.
- RabbitMQ outage must not cause an Outbox message to be falsely marked Published.
- A crash after Confirm may cause a duplicate publish; Consumers must tolerate it.
- Notification database failure must roll back and be recovered by the database scheduler without RabbitMQ redelivery.
- A Webhook failure must retry only its own Delivery; missing/disabled endpoints must become Skipped.
- Backfill must preserve known statuses and reconcile LegacyUnknown independently of RunId.
- Retention must preserve Outbox payloads while any delivery is Pending or Failed.