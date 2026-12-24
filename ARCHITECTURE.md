# CRM Refactor Architecture

This document answers the four architecture questions defined by the project brief.

## 1. What stays in CRM, what becomes independent, and why?

CRM remains the system of record and owns Tenant/Contact validation, Activity registration, idempotency, the monotonic `Contact.LastActivityAt` update, and the atomic creation of two `ActivityDelivery` rows plus one `OutboxMessage`. The Notification record is also CRM data. These writes share one SQL Server transaction so a successful API response means the Activity and its work schedule are durable.

External side effects are independent of the API request. A dedicated Worker publishes Outbox events to RabbitMQ and processes the Notification and Webhook channels independently. RabbitMQ provides transport isolation; the Notification processor writes the internal Notification record, while the Webhook processor owns outbound HTTP, destination response classification, retries and leases. This boundary keeps request latency and Activity availability independent of broker and destination availability, and prevents a failure in one delivery channel from changing the other channel's state.

## 2. Is communication synchronous or asynchronous? What happens during outages?

Only validation and the SQL transaction are synchronous with `POST /activities`. After Commit, the API returns; the Outbox Publisher sends `ActivityCreated.v1` asynchronously to the durable `activity.events` topic exchange. It records `PublishedAt` only after RabbitMQ confirms publication.

If RabbitMQ is unavailable, the Outbox row remains unpublished and is reclaimed after its lease expires or the Publisher retries. Worker startup waits for RabbitMQ readiness (30-second start timeout) before hosted publishing services run. If a Notification message reaches the broker error queue after a database failure, the Notification retry scheduler independently finds its still-Pending delivery through the published Outbox payload and invokes the same transactional, idempotent processor. If the Notification database transaction fails, it rolls back and the row remains Pending for a later poll.

Webhook delivery is independent. Transient destination failures persist `NextAttemptAt` and a lease; the scheduler retries with exponential backoff up to five total HTTP attempts. Permanent HTTP 4xx responses become Failed. A missing or disabled endpoint becomes Skipped. Delivery is at-least-once: the receiver must deduplicate using `X-Event-Id` because a successful external request can be repeated if its response or the Worker's final database update is lost.

## 3. What is the Migration, Deploy and Backfill order while old and new versions coexist?

1. Take and verify a restorable backup. Inspect the actual legacy schema and inventory the distinct positive TenantIds in both `cntContact` and `crmActivity`.
2. Apply additive schema migrations first. The Tenant migration creates a Tenant row for every distinct legacy TenantId from both tables, then adds independent single-column foreign keys with `WITH NOCHECK`; it does not introduce a composite Contact/Tenant FK. Deploy the new API while keeping the new Worker stopped.
3. During coexistence, let the legacy dispatcher remain the only dispatcher for legacy side effects. Do not run the old and new delivery dispatchers concurrently. Keep the new Worker completely stopped: setting Outbox publishing to false is not sufficient because the Notification and Webhook retry schedulers run independently. New API writes can accumulate durable Outbox work while the Worker is stopped.
4. Drain and stop all legacy API writers and every legacy delivery dispatcher, then wait for in-flight transactions to finish. Stopping only the dispatcher is insufficient: an old API instance can still insert a legacy Activity after the final scan. Run `BackfillActivityDeliveries.sql` with `@ApplyChanges = 1`. Reuse a RunId to resume an interrupted scan; use a new RunId for a fresh scan of Activities created after an earlier checkpoint. Every apply execution independently promotes `LegacyUnknown` rows to Done when the corresponding legacy success flag has since become true.
5. Review remaining `LegacyUnknown` rows. Use the resolution script only for an evidence-backed MarkDone or an explicitly approved Resend. Then start the new Worker and enable Outbox publishing. Verify queue topology, delivery counts and recovery metrics before removing any legacy compatibility fields. Do not drop legacy flags as part of this cutover without a separate approved migration.

Online index creation is used where the SQL Server edition/tier supports it. Unsupported editions require a planned offline-index maintenance window.

## 4. How are failures recovered and what proves migration correctness?

Recovery is durable and database-backed: Outbox leases and Publisher Confirms recover publication; the Notification scheduler recovers Pending work from published Outbox payloads; the Webhook scheduler uses persisted retry times, leases and attempt limits; and Backfill checkpoints support restart. `LegacyUnknown` is never automatically resent. The principal operational indicators are the count and age of unpublished Outbox rows, Pending deliveries by channel, expired leases, Webhook attempts and failures, Skipped deliveries, remaining LegacyUnknown rows, and cleanup counts.

Migration validation compares the TenantId union in both legacy tables with persisted Tenant rows, checks for orphan references, verifies both independent foreign keys and their trust state, checks the expected indexes and `__EFMigrationsHistory`, and confirms there are no pending EF model changes. Automated SQL Server tests migrate a temporary database through the full chain and verify multi-Tenant legacy preservation, the absence of a composite FK and online-index creation. The full integration suite must pass with SQL Server and RabbitMQ enabled and zero skipped tests. Production cutover still requires a representative legacy-database rehearsal, a restorable backup and an operational sign-off.