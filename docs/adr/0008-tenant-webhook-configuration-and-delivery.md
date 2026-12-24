# ADR-0008: Tenant Webhook Configuration and Delivery

- Status: Accepted
- Date: 2026-12-24

> **Subsequent amendment:** ADR-0010 adds database-backed Notification recovery, terminal Webhook `Skipped` semantics for missing/disabled endpoints, and MassTransit startup readiness. The Webhook retry policy below remains current.
## Context

Activity delivery has two independent channels: Notification and Webhook. Each Tenant may configure its own destination. Webhook delivery must survive Worker restarts, RabbitMQ redelivery and transient destination failures without relying on an in-memory retry timer or a RabbitMQ delayed-message plugin.

## Decisions

### Tenant-owned destination

- A Tenant has at most one TenantWebhookEndpoint record.
- The record contains TenantId, Url, IsEnabled, AuthenticationType, CreatedAt and UpdatedAt.
- TenantId is both the primary key and a foreign key to Tenants.
- The current authentication type is None. No credential is stored or sent.
- Future authentication must introduce a deliberate secret-storage design (encrypted secret store or equivalent); credentials must not be added as plaintext configuration.
- The API exposes GET /webhook-settings and PUT /webhook-settings, both scoped through the validated X-Tenant-Id context and global query filter.

### Delivery topology

- The durable topic exchange is activity.events.
- Both activity-notifications and activity-webhooks are durable queues bound with routing key activity.created.
- Each channel has an independent Consumer and acknowledgement lifecycle.
- The Webhook Consumer performs the first HTTP attempt. It sends ActivityCreatedV1 as JSON with X-Event-Id, X-Event-Type and X-Tenant-Id headers.
- Redirects are disabled. The destination must be an absolute HTTP or HTTPS URL without user information or a fragment.
- HTTP timeout is configured independently from the RabbitMQ consumer retry policy.

### Durable retry

- Retry state is stored in the Webhook row of ActivityDelivery: AttemptCount, LastAttemptAt, NextAttemptAt, LastError, LeaseUntil and LeaseToken.
- The first HTTP attempt is attempt 1. There are at most five total attempts.
- The default exponential delay sequence is 1, 2, 4 and 8 minutes after attempts 1 through 4. Polly.Contrib.WaitAndRetry calculates the delays.
- A valid Retry-After value on HTTP 429 or 408 is honored when it exceeds the calculated delay.
- HTTP 2xx marks the delivery Done.
- HTTP 408, 429, 5xx, network errors and request timeouts are transient. They schedule another attempt while attempts remain.
- Other HTTP 4xx responses are permanent and mark the delivery Failed.
- After the fifth unsuccessful attempt, the delivery becomes Failed.
- A Worker BackgroundService polls due rows and processes retries directly. It also recovers a delivery whose Worker lease expired after a crash. This avoids dependence on RabbitMQ delayed-message plugins.
- Conditional SQL updates and per-delivery leases prevent concurrent Workers or duplicate broker messages from processing the same attempt concurrently.
- Outbox cleanup must preserve an old published Outbox row while any channel delivery for its Activity is still Pending, because retry recovery needs the original event payload.

## Delivery guarantee

Delivery is at-least-once, not exactly-once. A Worker can send the HTTP request successfully and crash before committing Done; after lease expiry the request may be sent again. Receivers should deduplicate using X-Event-Id.

## Security and operational limitations

- Tenant header validation is not authentication or authorization. The current API is still an unauthenticated development implementation; webhook settings management must not be exposed publicly until Tenant authorization is implemented.
- URL syntax validation and disabled redirects do not fully prevent server-side request forgery. Production deployment must enforce outbound network egress restrictions and an approved destination policy.
- HTTPS should be preferred for production destinations.
- The current authentication mode is intentionally None.
