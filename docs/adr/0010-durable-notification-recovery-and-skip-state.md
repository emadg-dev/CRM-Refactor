# ADR-0010: Durable Notification Recovery and Skipped Delivery State

- **Status:** Accepted
- **Date:** 2026-12-24
- **Extends:** ADR-0001, ADR-0003 and ADR-0008

## Context

The Notification Consumer uses bounded immediate RabbitMQ retries. When a database outage outlasts those retries, MassTransit moves the message to its error queue while the SQL Delivery row remains Pending. Webhook already has a database-backed retry scheduler, but Notification did not. Separately, a Tenant with no configured or enabled Webhook destination is not a failed delivery; no HTTP attempt was possible or required.

## Decisions

### Notification recovery from the database

- Extract Notification persistence into `NotificationDeliveryProcessor`, shared by the MassTransit Consumer and a Worker retry scheduler.
- The scheduler scans Pending Notification deliveries whose Outbox event is published or whose persisted NextAttemptAt is due, loads the authoritative payload from Outbox and invokes the same processor directly. It does not depend on RabbitMQ redelivery or an in-memory timer.
- The processor uses a conditional Pending-to-Done SQL update and inserts the Notification in the same transaction. Concurrent Consumer and scheduler execution is safe: only one transition succeeds, and the Notification unique index remains the final safeguard.
- Transient database failures leave the transaction rolled back and the Delivery Pending for a later poll. Invalid or inconsistent Outbox payloads are marked Failed for investigation.
- A filtered index on `(NextAttemptAt, ActivityId)` for Pending Notification deliveries supports the scheduler scan.

### Skipped Webhook deliveries

- Add `DeliveryStatus.Skipped = 4` as a terminal status.
- A missing or disabled Tenant Webhook endpoint transitions the Webhook Delivery to Skipped without making an HTTP request. The non-network attempt is not counted.
- Skipped is distinct from Failed: it is not retried and does not block eligible Outbox retention cleanup.
- Existing numeric status values remain unchanged.

### Broker startup readiness

- Configure MassTransit `WaitUntilStarted = true` with a 30-second start timeout.
- Worker hosted publishing and retry services must not begin before the RabbitMQ bus has connected and declared its topology.

## Consequences

- Notification delivery remains recoverable after RabbitMQ moves a message to its error queue, provided the Outbox payload is retained.
- Notification processing remains idempotent when the original broker message and the database scheduler race.
- Notification retry is indefinite for transient database failures; poison or inconsistent event data becomes Failed and requires investigation.
- Operators must monitor Pending Notification age, Failed and Skipped counts, Webhook retry age, expired leases and Outbox publication lag.
- Delivery remains at-least-once, not exactly-once.

## Related

- [ADR-0001](0001-activity-lifecycle-and-delivery.md)
- [ADR-0003](0003-outbox-publishing-retention-and-legacy.md)
- [ADR-0008](0008-tenant-webhook-configuration-and-delivery.md)