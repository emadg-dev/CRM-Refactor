# ADR-0003: Outbox, RabbitMQ, Retention and Legacy Backfill

- **Status:** Accepted
- **Date:** 2026-12-23
- **Scope:** Stages 3–5

## Context

The Outbox must recover from Publisher crashes. Multiple Publishers may run concurrently. Notification and Webhook Consumers require independent Ack and Retry behavior. Legacy data may contain flags that do not conclusively represent actual delivery outcomes.

## Decision

### Publisher and Lease

- Implement a dedicated .NET Worker using MassTransit RabbitMQ.
- Claim messages atomically in SQL Server using `UPDLOCK`, `READPAST` and `ROWLOCK`.
- Use LeaseUntil and LeaseToken to recover messages claimed by a stopped Publisher.
- Renew each row's lease before publishing and periodically while waiting for Broker confirmation; stop publication if the lease is lost.
- Publish the typed `ActivityCreatedV1` contract through MassTransit.
- Use durable topic exchange `activity.events` and routing key `activity.created`.
- Enable RabbitMQ Publisher Confirms and set `PublishedAt` only after a successful confirmed publish.
- Use persistent message delivery.
- Complete or release a Lease only when the LeaseToken matches.
- Treat the Outbox column EventId as authoritative when reading legacy payloads that predate EventId in the serialized contract.

### Queue Deployment Gate

- Create independent durable queues for Notification and Webhook with their respective Consumers in Stage 4.
- Bind both queues to `activity.events` using `activity.created`.
- Keep `Outbox:PublishingEnabled=false` in the Compose configuration until those queues and bindings have been deployed and verified. This avoids publishing to an exchange without Consumer queue bindings.

### Delivery and Consumers

- Each queue has its own acknowledgement lifecycle.
- The Notification queue is named `activity-notifications`, is durable, and binds directly to `activity.events` with routing key `activity.created`.
- Notification processing verifies Activity/Tenant ownership, then uses a conditional Pending-to-Done update as the concurrency gate. Notification insertion and Delivery completion occur in one SQL transaction.
- MassTransit acknowledges only after the Consumer returns successfully, which occurs after Commit. Consumer exceptions are retried and eventually routed to the endpoint error queue.
- Failed and LegacyUnknown Notification deliveries are not automatically processed.
- The independent Webhook queue and Consumer will be deployed only after the per-Tenant destination/configuration contract is decided.
- Send Webhooks with the `X-Event-Id` header and a bounded timeout.
- The current Webhook limit is five total attempts, including the initial attempt.
- Duplicate delivery is expected; Consumers and destinations must support Deduplication using the Event ID.

### Retention

- Retention duration is configurable; the implementation currently uses an initial default of 30 days, subject to operational/business approval.
- Cleanup is independently gated by `Outbox:CleanupEnabled` and disabled in Docker Compose until the retention period is approved.
- Only Published Outbox messages older than the Retention Period are eligible for deletion.
- Pending and Failed messages must never be automatically deleted.
- Cleanup is batch-based and logs deleted counts.

### Legacy Backfill

- Map legacy flag value 1 to Delivery status Done.
- Map legacy flag value 0 to LegacyUnknown, not Pending.
- Backfill must be batch-based, repeatable and checkpointed.
- Never automatically resend LegacyUnknown records.
- Run final Backfill and Reconciliation after the legacy version has been shut down.
- Resend from LegacyUnknown is allowed only through a reviewed, controlled operation.

## Options Considered

| Topic | Options | Decision |
|---|---|---|
| Outbox selection | Simple SELECT / Claim with Lock and Lease | Lock and Lease; prevent concurrent claims and recover after crashes |
| Broker integration | Direct RabbitMQ client / MassTransit | MassTransit RabbitMQ transport |
| Exchange type | Direct / Topic | Durable topic exchange for routing to independent Consumer queues |
| PublishedAt timing | Before Publish / After Confirm | After Confirm; reduce the risk of marking a lost message as published |
| Queues | Shared / Independent | Independent; Ack and failure handling remain isolated |
| Retry | Unlimited / Limited | Five total Webhook attempts; prevent endless Retry |
| Retention | Delete all / Keep all forever / Selective Retention | Only old Published messages; preserve Pending and Failed for recovery |
| Legacy zero flag | Pending / LegacyUnknown | LegacyUnknown; absence of a success flag does not prove non-delivery |

## Consequences

- A crash after Broker Confirm but before saving PublishedAt may cause republishing; this is expected under At-least-once delivery.
- Consumers must be idempotent.
- Queue declarations and bindings must exist before Outbox publishing is enabled.
- The 30-day retention default must be reviewed before production use.
- Runtime values for Lease, Batch Size and Backoff remain configurable and should be tuned using operational evidence.
- The policy for distinguishing transient and permanent HTTP Webhook errors remains open.
- Migration and Backfill against a real legacy/production database require schema inspection, a Backup and a Cutover plan.

## Subsequent implementation amendments

The original deployment gate and Consumer notes above describe the Stage 3 design at acceptance time. The current Compose deployment has both durable queues declared by the Worker and enables Outbox publishing; MassTransit startup now waits for broker readiness. Notification database recovery is supplemented by a dedicated scheduler that replays Pending work from the published Outbox payload. See [ADR-0010](0010-durable-notification-recovery-and-skip-state.md). Production-safe multi-Tenant migration behavior is recorded in [ADR-0009](0009-production-safe-tenant-migration.md).
## Related

- [ADR-0001](0001-activity-lifecycle-and-delivery.md)
- [ADR-0002](0002-activity-registration-and-idempotency.md)
