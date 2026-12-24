# CRM Refactor - Verification Plan and Results

## Scope

This document records the current automated verification and clean-environment evidence for the Activity registration, Outbox, Notification, Webhook and legacy migration workflow. It is an acceptance record, not a development-stage checklist.

## Test environment

- .NET 10 / EF Core 10.
- SQL Server 2022 Developer for local integration and migration tests.
- RabbitMQ 4 with MassTransit.
- xUnit.
- SQL Server integration tests use isolated generated databases or uniquely generated test records.
- RabbitMQ integration tests use uniquely named test queues.
- Never point tests or rehearsal scripts at Production or a shared database.
- Stop the application Worker while running the shared-database test suite. Its Outbox Publisher competes with test-owned Outbox rows. Restart it after the suite.

## Automated coverage

| Area | Verified scenarios |
|---|---|
| Activity API | HTTP registration, Tenant resolution, validation, duplicate response, conflict response and cross-Tenant isolation |
| Idempotency | Canonical request hashing, case-sensitive keys, Tenant-scoped uniqueness and 20 concurrent requests with exactly one Activity |
| Transaction | Injected SQL Server constraint failure during Outbox insertion proves rollback of Activity, Contact.LastActivityAt, both Delivery rows and Outbox |
| LastActivityAt | Conditional update never moves the timestamp backwards |
| Outbox | SQL lease claiming, concurrent publishers, RabbitMQ publication, publisher confirmation, retry and expired-lease recovery |
| Notification | Consumer idempotency, transactional insert, duplicate delivery, retry scheduler recovery and failure rollback |
| Webhook | Real HTTP response classification, success, permanent 4xx, transient 408/429/5xx, Retry-After, timeout, persisted retry, restart recovery, Skipped and stable event headers |
| Backfill | Dry-run, bounded batches, checkpoint resume, completed-RunId rerun, LegacyUnknown reconciliation, preservation of known states and reviewed replay |
| Migrations | Fresh database, simulated legacy schema, multi-Tenant ID preservation, independent Tenant FKs, no composite Contact/Tenant FK and idempotent SQL script |
| End-to-end | Real HTTP API request -> SQL transaction -> Outbox -> RabbitMQ -> production Notification/Webhook consumers -> SQL Notification and local HTTP Webhook receiver |

## Transaction rollback proof

Test: ActivityRegistrationSqlServerTests.RegisterAsync_RollsBackActivityContactDeliveryAndOutboxWhenOutboxInsertFails

The test adds a temporary WITH NOCHECK CHECK constraint to OutboxMessage, forcing the final Outbox insert to fail after the Activity insert and Contact update have executed inside the transaction.

The test verifies:
- SQL Server returns constraint violation 547.
- No Activity remains.
- No ActivityDelivery rows remain.
- No OutboxMessage remains.
- Contact.LastActivityAt is exactly its original value.
- The temporary constraint is removed in finally.

This is a database-level failure injection; it does not depend on an application mock.

## End-to-end proof

Test: ActivityPipelineEndToEndSqlServerTests.HttpApi_PersistsOutbox_PublishesToRabbitMq_AndCompletesNotificationAndWebhook

The test starts:
- The actual Activity HTTP endpoint and Tenant middleware in a local Kestrel host.
- A MassTransit RabbitMQ bus with the production NotificationConsumer and WebhookConsumer.
- The production OutboxPublisherService.
- A local HTTP listener acting as the external Webhook destination.

The test sends an HTTP POST with X-Tenant-Id and Idempotency-Key, then verifies the HTTP 201 response, broker publication, PublishedAt, one persisted Notification, both Delivery rows in Done and the received Webhook payload and headers.

## Legacy migration and scale rehearsal

Test: LegacyMigrationRehearsalSqlServerTests.LegacySchemaMigrationAndBackfill_HandleLargeDatasetAndConcurrentNewApiWrites

The test creates a temporary database with only the legacy cntContact and crmActivity schema, seeds 50,000 legacy Activities, applies the complete EF migration chain, and runs the real Backfill SQL script with a batch size of 500. A new API-style Activity with its own Pending Delivery and Outbox rows is committed after the first Backfill checkpoint while the Backfill is still running.

**Measured local result (2026-12-24):**

| Metric | Result |
|---|---:|
| Legacy Activities | 50,000 |
| Tenant rows preserved | 1 |
| EF migration duration | 1.02 seconds |
| Backfill duration, batch size 500 | 4.11 seconds |
| Delivery rows after concurrent API write | 100,002 |
| Legacy Done deliveries | 41,666 |
| LegacyUnknown deliveries | 58,334 |
| Backfill checkpoint processed | 50,001 |
| Completed RunId rerun | No duplicates; existing Pending API deliveries preserved |

The measured timings are from the local SQL Server 2022 Developer container and are not a production capacity benchmark. Production timing depends on hardware, edition, database size, indexes, transaction log throughput, contention and workload. A representative restorable customer backup is still required before a real cutover.

## Local commands

Start the isolated SQL Server and RabbitMQ Compose services, but stop the application Worker before running tests:

    docker compose stop worker

    # Configure CRM_TEST_CONNECTION_STRING and CRM_TEST_RABBITMQ_*.
    dotnet test CRM.slnx -c Release

    docker compose start worker

For the full acceptance run, provide both SQL Server and RabbitMQ settings and require zero failed and zero skipped tests.

## Hosted CI

.github/workflows/ci.yml runs on pushes and pull requests targeting main, and on manual dispatch. It provisions ephemeral SQL Server and RabbitMQ services, restores tools and packages, builds Release, builds the Docker image, applies EF migrations and runs the complete test suite. The latest hosted run and branch-protection state must be verified on GitHub after push.

## Operational constraints

- The final Backfill must run only after all legacy API writers and all legacy delivery dispatchers have been drained and stopped. Stopping only the dispatcher is insufficient if an old API instance can still create legacy Activities after the final scan.
- Keep the new Worker stopped until the final Backfill and LegacyUnknown review are complete. Disabling only Outbox publishing is insufficient because retry schedulers run independently.
- Use the same RunId to resume an interrupted Backfill. Use a new RunId for a fresh full scan that must discover Activities created after an earlier completed checkpoint.
- Do not automatically resend LegacyUnknown deliveries.
- Do not remove legacy flags until reconciliation and operational sign-off are complete.
- The test environment is not Production; no Production database has been migrated.

## Latest local acceptance status

The focused acceptance run for transaction rollback, the full HTTP-to-RabbitMQ-to-Webhook path and the 50,000-row legacy migration rehearsal passed 3/3 tests. The final full Release suite passed **52 tests, 0 failed, 0 skipped** with SQL Server and RabbitMQ enabled. The Release build completed with **0 warnings and 0 errors**.
