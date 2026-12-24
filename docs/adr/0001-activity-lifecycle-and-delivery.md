# ADR-0001: Activity Lifecycle and Independent Delivery Channels

- **Status:** Accepted
- **Date:** 2026-12-23
- **Scope:** Domain model and asynchronous Activity processing

## Context

Activity registration must be fast and independent of external service availability. After an Activity is registered, side effects such as an internal Notification and an external Webhook may be required. A failure or delay in one channel must not block registration or affect another channel. The SQL transaction and Broker boundary also prevents a practical end-to-end Exactly-once guarantee.

## Decision

1. Activity is the primary business event and does not carry one overall delivery status.
2. Each channel has an independent ActivityDelivery record; at minimum, Notification and Webhook.
3. The original delivery statuses were Pending, Done, Failed and LegacyUnknown. ADR-0010 adds terminal Skipped for a Webhook with no enabled destination.
4. Activity and OutboxMessage are committed in the same SQL transaction (Transactional Outbox).
5. The Outbox Publisher sends persistent messages to RabbitMQ; the system provides At-least-once delivery.
6. Consumers must be idempotent because duplicate delivery is possible.
7. Notification is a business record separate from ActivityDelivery.
8. All system timestamps are stored in UTC.

## Options Considered

| Option | Evaluation |
|---|---|
| Execute Notification and Webhook synchronously inside the API | Rejected; it makes API latency and availability depend on external services. |
| Publish directly to RabbitMQ after database Commit | Rejected; a crash between Commit and Publish can lose the message (Dual Write). |
| Transactional Outbox | Selected; business data and the intent to publish are persisted in one transaction. |
| One Status on Activity | Rejected; channel states are independent and one channel's failure must not change another's state. |
| Exactly-once delivery | Rejected; it cannot be practically guaranteed across SQL Server and RabbitMQ. At-least-once with Deduplication is selected. |

## Consequences

- The API guarantees durable Activity and Outbox registration, not successful Webhook delivery.
- A message may be published or consumed more than once; Consumers must tolerate duplicates.
- Each channel has independent Retry and completion state.
- Notification insertion and its Delivery status update must occur in one local transaction.
- A legacy flag value of zero does not prove that an operation never happened; Backfill uses LegacyUnknown.
- The SQL Server clock must be synchronized using NTP.

## Related

- [ADR-0002](0002-activity-registration-and-idempotency.md)
- [ADR-0003](0003-outbox-publishing-retention-and-legacy.md)
- [ADR-0010](0010-durable-notification-recovery-and-skip-state.md)
