# CRM Refactor Implementation Checklist

This document tracks implementation progress. Checked items reflect changes and verification actually completed; unchecked items must not be treated as completed.

## Stage 0 - Project Structure and Baseline

- [x] Create the Solution structure and Core, Infrastructure, API and Worker projects.
- [x] Separate domain entities from EF Core dependencies.
- [x] Correct the Entities folder name and namespaces.
- [x] Define separate entity configurations.
- [x] Configure DbContext and configuration discovery.
- [x] Make the Baseline migration conditionally create missing legacy tables.
- [x] Keep Baseline Down empty to avoid dropping legacy tables.
- [x] Remove template code and default Class1 files.
- [x] Remove unnecessary package references and align EF Core versions.
- [x] Complete a successful restore.
- [x] Complete a successful build with zero warnings and zero errors.
- [x] Use EF Tools to verify that there are no pending model changes.
- [x] Run git diff whitespace checks.
- [x] Create commit `914de28`.

Note: The actual database state and `__EFMigrationsHistory` have not yet been inspected.

## Stage 1 - Expand Migration and New Data Model

- [x] Add nullable RequestKey and RequestHash columns to CrmActivity.
- [x] Add a filtered unique index on TenantId and RequestKey.
- [x] Create the ActivityDelivery entity and table with primary key (ActivityId, Channel).
- [x] Create the OutboxMessage entity.
- [x] Create the Notification entity and table with a unique constraint on ActivityId.
- [x] Add a separate configuration for each entity.
- [x] Create an additive migration compatible with the legacy version.
- [x] Generate an idempotent SQL script.
- [x] Review the SQL script and confirm that the changes are additive and do not drop legacy structures.
- [ ] Execute the SQL script against test databases (an empty database and a simulated legacy database).

## Stage 2 - Transactional Activity Registration and Idempotency

- [x] Implement `POST /activities` with TenantId supplied through the `X-Tenant-Id` request header.
- [x] Add scoped TenantContext and middleware to validate and resolve the Tenant header centrally.
- [x] Manually verify missing, malformed, non-positive and repeated Tenant headers return HTTP 400.
- [x] Manually verify valid header registration, duplicate handling, cross-tenant Contact isolation and removal of the old route.
- [x] Add a dedicated runnable `.http` request file for this endpoint, including missing and malformed Tenant header scenarios.
- [x] Normalize Title with Trim while preserving case; reject empty or over-200-character normalized values.
- [x] Trim Idempotency-Key, preserve its case and enforce case-sensitive equality in SQL Server.
- [x] Add a migration that changes RequestKey to Latin1_General_100_BIN2 while dropping and recreating the dependent unique index.
- [x] Generate the idempotent migration script and apply the migration to the isolated Compose database.
- [x] Generate CreatedAt in the database using SYSUTCDATETIME as the server registration timestamp (not client time).
- [x] Validate that the Contact belongs to the same Tenant.
- [x] Define deterministic canonicalization rules for TenantId, ContactId and Title, including stable property order and version 1.
- [x] Calculate SHA-256 from normalized request content, not raw JSON, and store RequestHash.
- [x] Manually verify equal hashes for JSON documents with different property order and conflicts for semantically different content.
- [x] Insert Activity, two Delivery rows and one Outbox row in a single transaction.
- [x] Update LastActivityAt conditionally so it can never move backwards; manually verified with a future timestamp.
- [x] Handle SQL Server unique-constraint violations 2601 and 2627; manually verified with 20 concurrent requests.
- [x] Return 201 for a new request.
- [x] Return 200 for a duplicate request with identical effective content.
- [x] Return 409 when the same key is reused with different effective content.
- [x] Return 404 when the Contact does not exist or belongs to another Tenant.
- [ ] Inject a failure after the Activity insert and verify that the entire transaction rolls back.

### Tenant Management (implemented as a prerequisite to further stages)

- [x] Add the persisted Tenant domain entity with TenantId, Name, IsActive and database-generated CreatedAt.
- [x] Add the Tenants table and independent single-column foreign keys from Contact and Activity using WITH NOCHECK; no composite FK is used.
- [x] Preserve every distinct positive TenantId from the union of legacy Contact and Activity rows; use deterministic placeholder names for unregistered IDs and reject non-positive IDs.
- [x] Add POST /tenants with name validation and no authentication in the current development scope.
- [x] Add GET /tenants, including inactive Tenants.
- [x] Add GET /tenants/validate/{tenantId}, returning identity and name when present and validity based on existence plus active status.
- [x] Resolve X-Tenant-Id centrally and reject nonexistent (404) and inactive (403) Tenants.
- [x] Add dedicated runnable HTTP request files for all Tenant endpoints.
- [x] Verify the current multi-Tenant migration against a temporary legacy SQL Server database with TenantIds sourced independently from Contact and Activity.
- [x] Apply all migrations to a fresh isolated SQL Server database and verify the Tenant API and middleware integration scenarios.
- [x] Define Infrastructure-level ITenantContext and share the scoped API TenantContext instance with CrmDbContext.
- [x] Apply global query filters to Contact and Activity; unresolved Tenant context returns no rows.
- [x] Apply inherited Tenant filters to ActivityDelivery, OutboxMessage and Notification through their owning Activity.
- [x] Remove explicit TenantId predicates from Activity registration lookups and Contact checks; the TenantId for writes comes from ITenantContext.
- [x] Return a neutral 404 response when a Contact is not visible in the current Tenant.
- [x] Keep the ordinary single-column Activity.ContactId foreign key to Contact.Id; no composite FK or alternate key is used for Tenant ownership.
- [x] Keep the final model free of composite Contact/Tenant FKs; remove unapplied obsolete composite-FK migrations and their idempotent scripts from the active migration chain.
- [ ] Add automated regression tests for unresolved context, all five filtered entity sets, filter bypasses, tracked-entity lookups and server-derived TenantId assignment.

## Stage 3 - Outbox Publisher

- [x] Implement the `CRM.Worker` BackgroundService to poll and publish Outbox messages.
- [x] Implement atomic message Claim/Lease using `LeaseUntil` and `LeaseToken`.
- [x] Use SQL Server `UPDLOCK`, `READPAST` and `ROWLOCK` when claiming batches.
- [x] Declare durable Notification and Webhook queues and bind them to the topic exchange.
- [x] Enable RabbitMQ Publisher Confirms.
- [x] Use durable topic exchange `activity.events` and routing key `activity.created`; MassTransit uses persistent delivery by default.
- [x] Set `PublishedAt` only after `IBus.Publish` completes with publisher confirmation enabled.
- [x] Configure a retention period for confirmed Published messages (initial default: 30 days; subject to operational approval).
- [x] Delete only Published messages older than the configured retention period, in bounded batches.
- [x] Explicitly protect Pending and Failed messages from cleanup.
- [x] Test retention against SQL Server data, including preservation of Pending and Failed messages.
- [x] Recover messages with expired leases through the next atomic claim.
- [x] Renew each row's lease before publishing and periodically while waiting for Broker confirmation.
- [x] Prevent concurrent Publishers from claiming the same row through SQL Server locking and lease tokens.
- [x] Verify RabbitMQ exchange declaration and end-to-end publishing with durable Consumer queues.

**Deployment safety:** Outbox publishing is enabled in Docker Compose after both durable Consumer queues were declared, bound and exercised. Each channel has an independent queue and Consumer.

## Stage 4 - Consumers and Delivery

- [x] Implement the Notification Consumer.
- [x] Use MassTransit-managed acknowledgement only after the Consumer returns successfully; the Consumer returns only after database Commit.
- [x] Change Notification Delivery status from Pending to Done.
- [x] Insert Notification and update Delivery in one transaction.
- [x] Prevent duplicate Notification creation through an atomic Pending-to-Done transition and the unique Notification.ActivityId index.
- [x] Declare durable `activity-notifications` queue and bind it to `activity.events` with routing key `activity.created`.
- [x] Verify Notification Consumer runtime delivery through RabbitMQ and database commit.
- [ ] Verify broker redelivery after Notification database failures.
- [x] Implement the Webhook Consumer.
- [x] Send X-Event-Id, X-Event-Type and X-Tenant-Id headers.
- [x] Configure an outbound HTTP timeout and disable redirects.
- [x] Implement persistent delayed Retry through ActivityDelivery.NextAttemptAt and a Worker scheduler.
- [x] Calculate exponential backoff with Polly.Contrib.WaitAndRetry and honor Retry-After.
- [x] Change status to Failed after five unsuccessful total attempts; classify permanent 4xx responses without retry.
- [x] Document the at-least-once guarantee and the possibility of duplicate delivery.
- [x] Add Tenant-scoped Webhook settings GET/PUT endpoints and a one-per-Tenant destination model.
- [x] Verify successful HTTP delivery and transition to Done.
- [x] Verify HTTP 429 retry and successful subsequent attempt (including Retry-After test destination).
- [x] Verify HTTP 400 is treated as permanent failure without retry.
- [x] Verify HTTP 503 uses exponential backoff and stops after five total attempts.
- [x] Verify persisted due retries are recovered by the scheduler after Worker restart.
- [x] Allow tenant-configured localhost, private IP literals and internal hostnames; validate only absolute HTTP(S) URL syntax.
- [x] Disable automatic HTTP redirects to prevent redirect-based destination bypass.
- [x] Verify HTTP timeout classification and retry behavior.
- [x] Verify RabbitMQ outage/reconnect and broker redelivery after Worker crash.
- [x] Define the compatibility boundary: legacy and new delivery dispatchers must not run concurrently; the new application leaves legacy flags unchanged, and the final Backfill runs after legacy dispatchers are stopped.

## Stage 5 - Backfill and Verification

- [x] Write a SQL Backfill script separate from EF migrations.
- [x] Run Backfill in batches.
- [x] Persist checkpoints and support safe reruns.
- [x] Map legacy flags independently: NotificationCreated=1 and WebhookSent=1 to Done.
- [x] Map legacy flags independently: NotificationCreated=0 and WebhookSent=0 to LegacyUnknown.
- [x] Prevent automatic delivery of LegacyUnknown records.
- [x] Allow LegacyUnknown resolution to Done only through the reviewed operator script.
- [ ] Shut down the legacy version before the final Backfill.
- [ ] Run a final Backfill after the legacy version is shut down.
- [x] Create a separate script for manually reviewed Resend operations.
- [x] Create dry-run preview and status-count verification queries.

## Stage 6 - Automated Tests

- [x] Create the Crm.Tests project, configure xUnit and add it to CRM.slnx.
- [x] Reference API, Infrastructure and Worker from the test project.
- [x] Use the isolated Docker Compose SQL Server and RabbitMQ services for real integration tests (Testcontainers intentionally deferred).
- [x] Add unit tests for Activity canonicalization, deterministic SHA-256 hashing and Webhook URL syntax.
- [x] Test Tenant isolation for Contact, Activity, ActivityDelivery, OutboxMessage, Notification and TenantWebhookEndpoint.
- [x] Test unresolved Tenant context returns no Tenant-owned rows.
- [x] Test Activity registration idempotency, same-key conflict, Tenant-scoped keys and case-sensitive RequestKey behavior.
- [x] Test LastActivityAt monotonicity.
- [x] Test 20 concurrent requests with the same Tenant and RequestKey; exactly one Activity, two Delivery rows and one Outbox row are created.
- [x] Test Webhook HTTP classification for 2xx, 3xx, 4xx, 408, 429 and 5xx responses.
- [x] Test persisted retry scheduling, Retry-After, timeout, lease cleanup and event/tenant headers.
- [x] Test Notification Consumer duplicate idempotency.
- [x] Inject a Notification insert failure and verify the Delivery transition rolls back; a subsequent redelivery succeeds.
- [x] Test Outbox publishing with MassTransit in-memory transport.
- [x] Test Outbox publishing against the live Compose RabbitMQ broker and verify PublishedAt after broker delivery.
- [x] Run all automated tests sequentially to prevent concurrent test Publishers from claiming each other's Outbox fixtures.
- [x] Run the complete solution test suite: 42 passed, 0 failed, 0 skipped (Release, SQL Server and RabbitMQ enabled).
- [x] Build the complete solution with zero warnings and zero errors.
- [x] Verify no pending EF model changes, valid Compose configuration and clean Git whitespace.
- [x] Verify test cleanup left zero test Tenants and zero temporary SQL test triggers in the Compose database.
- [x] Automate Backfill and controlled replay SQL script tests on a temporary migrated SQL Server database.
- [x] Test Outbox transport-pipeline rejection, persisted retry scheduling and lease release.
- [x] Test recovery of an expired Outbox lease through the live RabbitMQ broker.
- [x] Test two concurrent Outbox Publishers claiming and publishing 20 messages without duplicate delivery.
- [ ] Inject an actual RabbitMQ broker stop/restart or broker-generated AMQP Nack during an in-flight publish.
- [ ] Automate the full HTTP API-to-Worker-to-external-Webhook path.
- [x] Add a fresh-database migration test that verifies the final schema and absence of the composite Activity-to-Contact FK.
- [ ] Add migration acceptance against a simulated legacy database.
- [x] Add GitHub Actions CI for push to main, pull requests to main and manual dispatch; provision SQL Server and RabbitMQ services, migrate the CI database, build and run the complete test suite.
- [ ] Push the workflow to GitHub and confirm the first hosted Actions run.
- [ ] Configure branch protection to require the CI check before merging.

## Initial Compose and Documentation Setup (original stage numbering)

- [x] Create the ADR structure and record accepted architectural decisions for Stages 1A-5.
- [x] Record Stage 2 decisions: server-generated CreatedAt, canonical SHA-256, Idempotency and atomic transaction.
- [x] Record ADR-0005: resolve Tenant context from `X-Tenant-Id` instead of embedding TenantId in resource routes.
- [x] Create an index of open decisions for future stages.
- [x] Record ADR-0004 requiring a runnable HTTP request file for every API endpoint.
- [x] Create a multi-stage Dockerfile for the .NET 10 CRM API.
- [x] Create the base Compose setup for SQL Server 2022 and CRM API.
- [x] Add the db-init service to create an empty Crm database.
- [x] Add the standalone CRM.Migrator project to apply EF migrations.
- [x] Run migrations before API startup using the service_completed_successfully dependency condition.
- [x] Store the local SQL Server password in .env and provide .env.example; .env is ignored by Git.
- [x] Add RabbitMQ and CRM.Worker to Compose; enable Outbox publishing after Stage 4 queue bindings were verified.
- [x] Write a README covering prerequisites, setup and execution.
- [x] Document assumptions and limitations in the README.
- [x] Write an ARCHITECTURE.md document of no more than two pages.
- [x] Document service responsibilities and the Sync/Async flow.
- [x] Document system behavior during RabbitMQ and destination-service outages.
- [x] Document deployment order for old and new versions and the Migration/Backfill sequence.
- [x] Document error metrics, recovery and verification procedures.

## Stage 7 - Production-Safe Tenant Migration

- [x] Preserve every distinct positive TenantId found in the union of `cntContact` and `crmActivity`; preserve numeric IDs with IDENTITY_INSERT.
- [x] Reject non-positive legacy TenantIds; do not silently remap them.
- [x] Add independent single-column Tenant foreign keys with `WITH NOCHECK`; do not introduce a composite Contact/Tenant FK.
- [x] Keep the Tenant foreign keys enabled but untrusted until a separately planned validation operation.
- [x] Move large-table index creation into separate idempotent migrations using `ONLINE = ON` where supported.
- [x] Use a 300-second SQL command timeout in CRM.Migrator.
- [x] Remove unapplied composite-FK migrations and stale scripts from the active chain.
- [x] Add a SQL Server migration test with Contact-only and Activity-only Tenant IDs; verify the union, independent FKs, no composite FK and expected indexes.
- [x] Verify no pending EF model changes.
- [x] Commit Stage 7: `d1c5bbc`.

## Stage 8 - Delivery Reliability

- [x] Extract Notification database processing into a shared transactional, idempotent processor.
- [x] Add a database-backed Notification retry scheduler that recovers Pending deliveries from published Outbox payloads after RabbitMQ error-queue routing.
- [x] Add a filtered online index for Pending Notification retry scans.
- [x] Add terminal `DeliveryStatus.Skipped = 4` for missing or disabled Webhook endpoints; do not count a network attempt.
- [x] Keep Webhook retry recovery durable through persisted NextAttemptAt and delivery leases.
- [x] Reconcile LegacyUnknown to Done when a legacy flag changes to true, independently of RunId/checkpoint completion.
- [x] Configure MassTransit `WaitUntilStarted = true` and a 30-second startup timeout.
- [x] Add SQL Server integration tests for Notification/Webhook scheduler recovery, Skipped, and same-RunId Backfill reconciliation.
- [x] Full Release suite: 46 passed, 0 failed, 0 skipped.
- [x] Commit Stage 8: `cba2537`.

## Stage 9 - Documentation and Delivery

- [x] Write root README with prerequisites, Compose setup, `.env`, seed instructions, migrations, tests and operational limitations.
- [x] Write `ARCHITECTURE.md` (maximum two pages) answering the four project-brief questions.
- [x] Add ADR-0009 for production-safe multi-Tenant migration and ADR-0010 for Notification recovery/Skipped semantics.
- [x] Update Activity lifecycle notes, Backfill runbook and historical ADR amendment references.
- [x] Regenerate the full and per-migration idempotent SQL scripts from the current EF migration chain.
- [x] Remove obsolete idempotent scripts for deleted composite-FK migrations.
- [x] Make `dev-seed.sql` idempotent and Tenant-scoped; add SQL Server integration coverage.
- [x] Execute the generated All_Migrations idempotent SQL script twice against a temporary SQL Server database and verify the migration history, indexes and FK shape.
- [x] Add Notification retry defaults to Compose.
- [x] Update `TEST_PLAN.md` and this checklist with current Stage 7/8 evidence.
- [x] Full Release suite: 49 passed, 0 failed, 0 skipped with SQL Server and RabbitMQ enabled.
- [x] Commit Stage 9 after final document review and full test run: `b8f657d`.

## Stage 10 - Final Acceptance

- [x] Run the complete Release test suite with SQL Server and RabbitMQ enabled; result: 49 passed, 0 failed, 0 skipped.
- [x] Stop the application Worker during integration tests to prevent the live Outbox Publisher from competing with test-owned Outbox rows; restart and verify Worker afterward.
- [x] Perform a clean-environment Compose setup using isolated project `crm-stage10-acceptance`, dedicated volumes and non-conflicting host ports; existing Compose containers and volumes were not touched.
- [x] Build the standard multi-stage Dockerfile on Linux; API, Migrator and Worker restore/publish stages all succeeded.
- [x] Set explicit `/app/migrator` and `/app/worker` working directories; verify the Worker content root, MassTransit startup and retry schedulers.
- [x] Verify `dotnet build` (0 warnings/errors), `docker compose config --quiet`, `git diff --check` and no pending EF model changes.
- [x] Repeat Release build, tool restore, solution restore, EF database update and `git diff --check` after the clean-environment setup.
- [x] Verify generated idempotent SQL matches the current migration chain and contains no deleted composite-FK migrations; it was executed twice in a temporary SQL Server database.
- [ ] Verify GitHub Actions hosted run after the workflow is pushed; configure required branch protection (requires a push and repository administration access). The workflow now also builds the Docker image.
- [x] Review and document remaining production limitations: authentication/authorization, outbound network policy, retention approval and FK trust validation.
- [ ] Complete a representative legacy-database rehearsal with a restorable backup; no representative legacy backup was supplied for this local acceptance. Do not use Production for local acceptance tests.
- [x] Perform final repository audit and commit Stage 10 local acceptance; hosted CI, branch protection and representative legacy rehearsal remain external gates.
## Overall Status

- Stages 0-6: Implemented and committed. Historical Stage 6 verification recorded 42/42 passing before Stage 8 additions.
- Stage 7 - Production-Safe Tenant Migration: Completed and committed as `d1c5bbc`. Multi-Tenant legacy identity preservation, independent untrusted FKs, online indexes and SQL Server migration coverage are in place.
- Stage 8 - Delivery Reliability: Completed and committed as `cba2537`. Notification and Webhook have database-backed recovery, Skipped is terminal, Backfill reconciliation is independent of RunId, and Worker waits for RabbitMQ startup.
- Stage 9 - Documentation and Delivery: Documentation, ADRs, lifecycle notes, generated SQL scripts and idempotent development seed are complete. Full Release suite passed 49/49 with zero skips. Committed as `b8f657d` (`docs: finalize operational guides and deployment scripts`).
- Stage 10 - Final Acceptance: Local isolated Compose acceptance, standard multi-stage Docker build, migrations, API/Worker startup, idempotent seed, 49/49 Release tests and local CI workflow commands passed. Hosted GitHub Actions, branch protection and rehearsal against a representative legacy backup remain external gates.
- Production authentication/authorization, outbound egress controls, retention approval, validation/trusting of the `WITH NOCHECK` Tenant FKs and the actual production cutover remain outside local acceptance.
