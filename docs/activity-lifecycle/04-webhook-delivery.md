# Webhook Delivery Lifecycle

## Configuration

Each Tenant can store one Webhook destination through the Tenant-scoped API:

- GET /webhook-settings returns the current destination or an unconfigured response.
- PUT /webhook-settings creates or updates the destination URL and enabled state.
- The current AuthenticationType is None. No credentials are sent.
- A disabled or missing destination causes the Webhook Delivery to become Skipped. No HTTP request is made, AttemptCount is not incremented, the status is terminal, and the delivery is not silently left Pending.

## Event flow

1. Activity registration commits the Activity, Notification Delivery, Webhook Delivery and Outbox event in one SQL transaction.
2. The Outbox Publisher sends ActivityCreatedV1 to the durable activity.events topic exchange and marks the Outbox row published only after publisher confirmation.
3. RabbitMQ routes the event independently to activity-notifications and activity-webhooks.
4. The Webhook Consumer claims its ActivityDelivery row using a lease, then sends an HTTP POST with the versioned JSON event body and X-Event-Id header.
5. The Consumer commits the Delivery result before returning; MassTransit acknowledges the broker message only after the Consumer returns successfully.

## Retry behavior

- The first HTTP request is attempt 1; the configured maximum is five total attempts.
- Transient failures use a persisted NextAttemptAt and exponential backoff (default delays: 1, 2, 4 and 8 minutes).
- Polly.Contrib.WaitAndRetry supplies the exponential delay sequence.
- HTTP 429 and 408 responses honor Retry-After when it is longer than the calculated delay.
- HTTP 5xx, 408, 429, network errors and timeouts are retried.
- Other HTTP 4xx responses are permanent failures.
- A Worker BackgroundService polls due rows and also recovers attempts whose lease expired after a process crash.
- LeaseToken and LeaseUntil serialize competing Consumers and retry Workers.
- After the fifth unsuccessful attempt, the Delivery becomes Failed.

## Delivery guarantee and recovery

Webhook delivery is at-least-once. A destination can receive the same event more than once if the Worker crashes after the HTTP request succeeds but before SQL records Done. The destination should deduplicate requests by X-Event-Id.

The Outbox retention job preserves published Outbox rows while any Delivery for the Activity is Pending, so the retry scheduler can reconstruct the original versioned event after a restart.

## HTTP response classification

| Result | Delivery behavior |
|---|---|
| 2xx | Done |
| 408 | Retry |
| 429 | Retry; honor Retry-After |
| 5xx | Retry |
| Network error or timeout | Retry |
| Other 4xx | Failed immediately |
| Missing or disabled endpoint | Skipped; no HTTP request |
| Fifth unsuccessful attempt | Failed |

## Security notes

The current Tenant header is context resolution, not authentication or authorization. The current API is intended for development until authenticated Tenant authorization is implemented. Production deployment must restrict outbound network access to approved destinations to mitigate SSRF; redirects are disabled by the Worker.
