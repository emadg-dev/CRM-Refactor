# agents.md — CRM Refactor Engineering Guide

> This file is the repository-level working contract for AI agents and developers. Read it before inspecting or changing code. The ADRs under `docs/adr/`, lifecycle notes under `docs/activity-lifecycle/`, `TEST_PLAN.md` and `IMPLEMENTATION_CHECKLIST.md` are maintained project documentation and are tracked in Git.

## 1. Project purpose

Refactor the legacy CRM Activity write path without changing its business meaning:

1. Save an Activity.
2. Update the related Contact's `LastActivityAt`.
3. Create an internal Notification.
4. Send an external Webhook.

The target design makes Activity registration durable and atomic, while Notification and Webhook delivery run asynchronously and independently.

## 2. Repository and stack

- Repository root: the checked-out project directory; do not rely on a workstation-specific absolute path.
- Solution: `CRM.slnx`
- Target framework: .NET 10
- API: ASP.NET Core
- Persistence: EF Core 10 + SQL Server
- Messaging: RabbitMQ
- Worker: .NET BackgroundService
- Tests: xUnit; SQL Server and RabbitMQ integration tests run against isolated Docker Compose services. Testcontainers is deferred.
- Current branch: `main`

### Project responsibilities

| Project | Responsibility | Restrictions |
|---|---|---|
| `src/CRM.Core` | Domain entities and enums | No EF Core dependency; no Infrastructure references |
| `src/CRM.Infrastructure` | DbContext, EF configurations, migrations, persistence/infrastructure implementations | Owns database-specific behavior |
| `src/CRM.Api` | HTTP endpoints, validation, application composition | Must not perform external side effects synchronously in the Activity request |
| `src/CRM.Worker` | Outbox Publisher and message consumers | Must be resilient to restart, duplicate delivery and transient failures |
| `tests/CRM.Tests` | Unit and integration tests | Do not use EF InMemory for SQL transaction, index, locking or concurrency guarantees |

Naming currently has a historical mixture of `CRM` and `Crm`; do not rename projects/namespaces broadly as part of unrelated tasks.

## 3. Fixed architecture decisions

### Activity registration

Implemented endpoint:
`POST /activities`

Tenant context is supplied in exactly one `X-Tenant-Id` header and resolved by `TenantContextMiddleware` into a scoped `TenantContext`. Tenant-aware endpoints opt in with `TenantContextRequiredAttribute`; do not hard-code URL prefixes in the middleware, reintroduce TenantId route segments or parse the header inside individual endpoints. The header is not authorization: when authentication is implemented, verify the principal is authorized for the selected Tenant.

Tenant-aware endpoints require a resolved TenantContext. EF Core global query filters scope Contact, Activity, ActivityDelivery, OutboxMessage and Notification reads to that context; a missing or cross-Tenant Contact is treated as not found (HTTP 404). Registration must commit these changes in one SQL transaction:

1. Insert `crmActivity`.
2. Update `cntContact.LastActivityAt` without moving it backwards.
3. Insert `ActivityDelivery(Notification, Pending)`.
4. Insert `ActivityDelivery(Webhook, Pending)`.
5. Insert one `OutboxMessage(ActivityCreated)`.

Return success only after SQL Commit. A successful API response means durable registration, not successful Webhook delivery.

### Idempotency

- Request key is scoped to Tenant.
- `crmActivity.RequestKey` and `RequestHash` are nullable to preserve legacy rows.
- A filtered unique index on `(TenantId, RequestKey)` where RequestKey is not NULL is the final concurrency guard.
- Do NOT hash raw JSON.
- Canonicalization v1 includes TenantId, ContactId and Title, serialized in the fixed JSON property order: version, tenantId, contactId, title. The numeric version is 1.
- Trim leading/trailing whitespace from Title and preserve casing; `Meeting` and `meeting` are different. Do not apply Unicode normalization or case folding in v1.
- Encode the canonical JSON as UTF-8 and calculate SHA-256; store the 64-character uppercase hexadecimal digest.
- Trim Idempotency-Key, allow 1–200 characters and preserve casing. RequestKey uses SQL Server collation `Latin1_General_100_BIN2` so unique-index and lookup semantics are case-sensitive.
- Incoming JSON property order must not affect the hash. Any future canonicalization change requires a new hash version and golden test vectors.
- Same key + same canonical hash => return the existing Activity (HTTP 200).
- Same key + different hash => HTTP 409.
- Handle SQL Server duplicate key errors 2601/2627 by ending the failed transaction and re-reading the row; never rely only on an application pre-check.

### Time

- Store system timestamps in UTC.
- Database defaults for creation timestamps use `SYSUTCDATETIME()`.
- This returns UTC `datetime2(7)`; data-type precision is not a guarantee of actual clock accuracy.
- SQL Server host clock must be synchronized (NTP).
- Event-specific timestamps such as LastAttemptAt, NextAttemptAt, CompletedAt and PublishedAt are set by the component that observes the event, not by a generic creation default.
- `LastActivityAt` must be monotonic: preserve the greater of the existing and incoming Activity timestamps.

### Delivery states

`DeliveryChannel`: Notification = 1, Webhook = 2.

`DeliveryStatus`:
- Pending = 0
- Done = 1
- Failed = 2
- LegacyUnknown = 3
- Skipped = 4 (terminal Webhook state when the Tenant has no enabled endpoint)

Each Activity has one delivery row per channel. Do not introduce one overall Activity status as a substitute for the two independent channel states.

### Outbox and RabbitMQ

- Activity, Delivery rows and Outbox row are committed atomically in SQL.
- Publisher claims rows with SQL Server `UPDLOCK`, `READPAST`, `ROWLOCK`, LeaseUntil and LeaseToken.
- Publish persistent messages and wait for RabbitMQ Publisher Confirm.
- Set `PublishedAt` only after successful Broker confirmation.
- Crash after Broker confirmation but before SQL update can cause republishing. This is expected.
- Delivery guarantee is at-least-once, not exactly-once. Consumers must be idempotent.
- Route the event to independent Notification and Webhook queues. Each queue has its own Ack and retry behavior.
- Notification insert and its Delivery=Done update must be in one SQL transaction; Ack only after Commit.
- `NotificationRetryService` recovers Pending Notification deliveries from published Outbox payloads after RabbitMQ error-queue routing; it shares `NotificationDeliveryProcessor` with the Consumer.
- `WebhookRetryService` recovers due Webhook deliveries and expired leases. Missing/disabled Webhook endpoints become Skipped, not Failed.
- MassTransit uses `WaitUntilStarted = true` with a 30-second start timeout before Worker hosted services begin.
- Webhook uses `X-Event-Id`, bounded timeout and retry. Current limit is five total attempts (initial attempt included), then Failed. Destination-side deduplication requires the destination to honor this event ID.

### Outbox retention

- Retention period is configurable; the current initial default is 30 days and requires operational/business approval.
- Only Published rows older than the retention period may be archived or deleted.
- Pending and Failed rows must remain; automatic cleanup must never remove them.
- Prefer auditable, batched, restartable archive/delete processing with counts and logs.
- Decide Archive versus Delete and the actual retention duration before implementation.

### Legacy migration and Backfill

Legacy tables:
- `crmActivity (Id, TenantId, ContactId, Title, CreatedAt, WebhookSent, NotificationCreated)`
- `cntContact (Id, TenantId, LastActivityAt)`

- Baseline migration represents the old schema and conditionally creates missing legacy tables; Baseline Down is intentionally empty.
- Existing legacy rows must not be blindly resent.
- Backfill maps old flag=1 to Done and old flag=0 to LegacyUnknown, not Pending.
- Backfill must be batched, checkpointed/restartable and idempotent.
- Run a final reconciliation after the old application version is shut down.
- Resending LegacyUnknown requires explicit review and a separate controlled operation.

## 4. Current database model / stage 1

Stage 1 has been implemented and committed:
- Nullable `RequestKey` and `RequestHash` on `crmActivity`.
- Filtered unique index `UX_crmActivity_TenantId_RequestKey`.
- `ActivityDelivery`, composite PK `(ActivityId, Channel)`, FK to `crmActivity`.
- `Notification`, unique index on ActivityId.
- `OutboxMessage`, unique EventId and unique `(ActivityId, EventType)`, pending filtered index.
- EF migration: `20261223115634_ExpandActivityDeliveryOutbox`.
- Idempotent script: `database/scripts/20261223115634_ExpandActivityDeliveryOutbox_Idempotent.sql`.
- Follow-up EF migration: `20261223140553_MakeRequestKeyCaseSensitive`, which drops and recreates the filtered unique index around the RequestKey collation change.
- Follow-up idempotent script: `database/scripts/20261223140553_MakeRequestKeyCaseSensitive_Idempotent.sql`.

Current committed stage checkpoints:
- Stage 7: `d1c5bbc` - production-safe multi-Tenant migration.
- Stage 8: `cba2537` - durable delivery recovery and Skipped state.
- Stage 9: `b8f657d` - documentation, ADRs, lifecycle notes, scripts and tests. Stage 10 local acceptance is complete (standard Docker build, isolated Compose, API/Worker, migration, seed and 49/49 tests). Stage 10 commit is pending; hosted CI, branch protection and a representative legacy backup rehearsal remain external gates.

The current EF chain contains seven migrations. The generated `All_Migrations_Idempotent.sql` has been applied twice to an empty temporary SQL Server database; the expected migration history, indexes and FK shape were verified. A separate migration test verifies multi-Tenant legacy preservation and rollback for non-positive TenantIds. No Production database has been migrated.
### Important migration caution

The generated idempotent script includes both Baseline and Expand. Baseline conditionally creates simplified legacy tables only when absent, then records the Baseline migration as applied. If the tables already exist, Baseline skips creation and does not validate their columns, types, keys, indexes or constraints. Before applying to a real legacy database, compare its actual schema with the model assumptions and inspect the script. Never run against production or an unknown database without explicit target confirmation and backup/restore plan.

The current Expansion migration's generated `Down()` drops the new tables, index and columns. Do not use `database update 0`, `migrations remove`, or a rollback in a shared/production database as a casual undo strategy. Baseline Down being empty does not make Expansion Down non-destructive.

## 5. Migration workflow

- Keep one migration per logical schema stage.
- Inspect generated C# migration, designer and model snapshot.
- Generate an idempotent SQL script and inspect it before applying.
- For SQL Server, use a dedicated test database first (empty DB and simulated legacy DB).
- The generated script is executed with SQL Server tooling such as SSMS or sqlcmd; it contains `GO` batch separators.
- EF CLI alternative for a confirmed target connection:
  `dotnet ef database update 20261223115634_ExpandActivityDeliveryOutbox --project src/CRM.Infrastructure/CRM.Infrastructure.csproj --startup-project src/CRM.Api/CRM.Api.csproj --context CrmDbContext`
- EF CLI uses the startup project's configured connection string unless explicitly overridden by application configuration. Verify the resolved server and database before running.
- Never put credentials in command history, commits, docs or logs. Prefer User Secrets or environment variables over committed appsettings credentials.
- For local Visual Studio debugging, `src/CRM.Api/appsettings.Development.json` is git-ignored and may hold the local connection string. A placeholder template is tracked as `appsettings.Development.example.json`. Set the launch profile environment to `Development` and start the Compose SQL Server first; from the host, use `localhost,1434`. Environment variables override JSON configuration.
- After applying, verify `__EFMigrationsHistory`, table/column/index definitions and row counts. Confirm existing legacy rows remain unchanged.
- Do not apply a migration automatically during application startup in shared environments.

## 6. Build, EF and Git commands

Run from repository root:

```powershell
dotnet restore CRM.slnx
dotnet build CRM.slnx --no-restore
dotnet ef migrations list --project src/CRM.Infrastructure/CRM.Infrastructure.csproj --startup-project src/CRM.Api/CRM.Api.csproj --context CrmDbContext
dotnet ef migrations has-pending-model-changes --project src/CRM.Infrastructure/CRM.Infrastructure.csproj --startup-project src/CRM.Api/CRM.Api.csproj --context CrmDbContext
git status --short
git diff --check
```

Before committing:
- Inspect staged diff and ensure only intended files are staged.
- Never stage user-owned unrelated changes.
- Use Conventional Commits.
- If the user has explicitly requested stage-by-stage commits, commit only after the stage is complete, relevant tests pass and the staged diff is reviewed. Otherwise request approval before committing. Never push without explicit authorization.
- Preserve pre-existing user-owned changes; never restore, overwrite or stage unrelated files.
- Project plans, ADRs and lifecycle notes are tracked documentation. If local `.git/info/exclude` rules still ignore them, force-add them when the documentation stage explicitly requires it.

## 7. Test strategy

### Stage 2 implementation status

- Implemented endpoint: `POST /activities`, with TenantId resolved from the `X-Tenant-Id` header by scoped middleware.
- Endpoint orchestration currently lives in `src/CRM.Api/Features/Activities/` as a vertical slice because the solution does not yet contain a dedicated Application project. Revisit this boundary before adding substantial application use cases.
- Runnable endpoint requests: `src/CRM.Api/Requests/Activities/register-activity.http`.
- Development-only seed: `database/scripts/dev-seed.sql`; run manually against the isolated Compose database only.
- Manual SQL Server integration verification passed for 201/200/409/404/400 responses, JSON property-order independence, Title trim/case preservation, case-sensitive keys, Tenant isolation, 20 concurrent duplicate requests and monotonic LastActivityAt.
- The xUnit test project covers canonicalization, Tenant filters, SQL Server idempotency/concurrency, Webhook processing, Notification rollback/redelivery and both database-backed retry schedulers. Activity-registration-specific fault injection remains open.
- The case-sensitive RequestKey migration has been applied to the isolated Compose database; EF reports no pending model changes.
- The Stage 2 API was verified through a local host process on `http://localhost:5056`. The current route is `POST /activities` and requires `X-Tenant-Id`; the old tenant route returns 404. Rebuild the Compose image with `docker compose up --build -d` after source changes before relying on the container API.

- Unit tests for deterministic canonicalization, hash, validation, mapping and retry scheduling.
- SQL Server integration tests for transaction rollback, unique filtered index, FK behavior, lock/lease claiming and concurrency.
- RabbitMQ tests for Publisher Confirm, redelivery and independent queues.
- Webhook tests using a controllable HTTP test server (for example WireMock.Net).
- Essential concurrency case: 20 simultaneous requests with the same Tenant and RequestKey produce exactly one Activity, two Delivery rows and one Outbox row.
- Backfill rerun must not duplicate rows or downgrade Done.
- Retention tests must prove Published-only cleanup and preservation of Pending/Failed.
- Do not use EF Core InMemory to claim relational correctness.

## 8. Implementation roadmap

1. **Stages 0-5 - Core implementation:** project structure, schema expansion, transactional Activity registration, Outbox publishing, independent delivery channels and legacy Backfill are implemented and committed.
2. **Stage 6 - Automated tests:** the historical Stage 6 full Release run passed 42/42. The current Stage 9 full run passed 49/49 with SQL Server and RabbitMQ enabled. This includes the generated idempotent migration script executed twice, the development seed executed twice and non-positive TenantId migration rollback.
3. **Stage 7 - Production-safe Tenant migration:** committed as `d1c5bbc`. The migration preserves all distinct positive TenantIds from both legacy tables, adds independent single-column FKs with `WITH NOCHECK`, rejects non-positive IDs, uses online index migrations where supported and a 300-second Migrator timeout.
4. **Stage 8 - Delivery reliability:** committed as `cba2537`. Notification and Webhook have database-backed recovery, Skipped is terminal, Backfill reconciliation is independent of RunId, and MassTransit waits for RabbitMQ startup.
5. **Stage 9 - Documentation and delivery:** README, two-page architecture, ADR-0009/0010, lifecycle notes, generated idempotent scripts and idempotent development seed are prepared for commit. The current full Release suite passed 49/49 with zero skips. Clean-environment walkthrough and the Stage 9 commit remain open.
6. **Stage 10 - Final acceptance:** hosted GitHub Actions verification, branch protection, clean-environment verification and final repository audit remain open.
## 9. Required collaboration behavior

- Work incrementally; implement only the stage or numbered items the user selects.
- Before coding, explain the problem, viable options, selected approach and why.
- Do not recreate existing work or add packages without a clear need.
- After changes, build and run relevant tests; clearly state what was not run.
- Explain transaction, crash, concurrency, retry and data-loss implications where relevant.
- Update the local implementation checklist and test plan as decisions or implementation status change.
- If the user has explicitly requested stage-by-stage commits, commit each completed stage only after its relevant tests pass and the staged diff is reviewed. Otherwise request approval before committing. Never push without explicit authorization.
- Communicate with the user in Persian unless they request another language.
- Write all repository documentation in English.
- Every API endpoint must have a dedicated runnable HTTP request file under `src/CRM.Api/Requests/<feature>/<endpoint>.http`; update it whenever the endpoint contract changes.
- Treat ADRs as the authoritative decision history. When an accepted decision changes, add a new ADR rather than silently rewriting history.
- Treat the Activity lifecycle documents as supporting design notes: when a decision changes, update the relevant ADR, supporting document, checklist and test plan in the same task.

## 10. Docker Compose development environment

The initial local container setup is implemented for the current executable scope:

- sqlserver: SQL Server 2022 Developer, persisted in the named volume crm_sql_data.
- db-init: waits for SQL Server and creates an empty database named Crm if it does not exist. It does not import an existing host database.
- migrator: a one-shot .NET console app that runs `CrmDbContext.Database.MigrateAsync()` against the Compose Crm database. It exits successfully when there are no pending migrations.
- api: built from the root Dockerfile using .NET 10 SDK/runtime images; waits until migrator completes successfully.
- Host SQL port is 1434 to avoid colliding with an existing SQL Server listening on localhost,1433. Connect from the host with localhost,1434; containers connect to sqlserver,1433.
- The Compose API is exposed at http://localhost:8080. OpenAPI is available at /openapi/v1.json in Development.
- Rebuild the Compose image with `docker compose up --build -d` after source changes before relying on the container API.
- SA_PASSWORD is loaded from the ignored root .env; .env.example is a template. Never commit .env.
- The compose connection string uses the internal service DNS name sqlserver, not localhost.
- src/CRM.Api/appsettings.json must not contain database credentials or a connection string. The API reads ConnectionStrings__Crm from environment variables (standard .NET configuration mapping). Docker Compose injects it from the ignored root .env. For local dotnet run, set $env:ConnectionStrings__Crm in the shell or use .NET User Secrets; .env is loaded automatically by Docker Compose, not by dotnet run.
- EF migrations are applied by the dedicated one-shot `migrator` Compose service before API startup, not by API startup itself. This automatic migration behavior is scoped to the isolated local Compose database on host port 1434; never point this Compose stack at the host SQL Server on port 1433 or a production/unknown database.
- The migrator uses the EF migration assembly in CRM.Infrastructure and applies pending migrations through `Database.MigrateAsync()`. Inspect migration code and target connection before running Compose. The current Baseline migration conditionally creates simplified legacy tables when absent; it does not validate an existing legacy schema.
- Compose includes CRM.Worker and RabbitMQ. Outbox publishing is enabled; MassTransit `WaitUntilStarted` gates Worker hosted services until the broker and queue topology are ready. Notification retry defaults are 5-second polling and batches of 50.

Commands from the repository root:

```powershell
docker compose config
docker compose build migrator
docker compose up -d
docker compose ps
docker compose logs -f migrator
docker compose logs -f api
docker compose down
```

 docker compose down preserves the named SQL volume. docker compose down -v deletes the container database volume and is destructive.

Important: the SQL Server inside Compose is a separate instance. The existing database at localhost,1433 is not copied into it. The first run creates a new Crm database and the migrator applies the pending EF migrations automatically; no legacy data is copied or seeded.

## Tenant model and management

- Tenant is a persisted CRM.Core entity representing one customer organization.
- Current fields: TenantId (int identity PK), Name (required, max 200, not unique), IsActive (default true), CreatedAt (database UTC default).
- Management APIs: POST /tenants, GET /tenants (includes inactive), GET /tenants/validate/{tenantId}.
- TenantId is also the externally entered Tenant code; do not introduce a separate code field without an approved decision.
- Tenant-aware APIs require X-Tenant-Id. Middleware must resolve the Tenant from the database and require it to be active before setting TenantContext. Unknown Tenant => 404; inactive Tenant => 403; malformed/missing/repeated header => 400.
- Tenant management endpoints do not require X-Tenant-Id.
- cntContact and crmActivity retain single-column FKs to Tenants.TenantId with NO ACTION delete behavior. crmActivity.ContactId uses an ordinary single-column FK to cntContact.Id; do not introduce a composite FK or alternate key for Tenant ownership.
- Keep TenantId off ActivityDelivery, OutboxMessage and Notification; their Tenant ownership is enforced through the owning Activity and global query filters.
- Global query filters apply to all Tenant-owned reads. An unresolved Tenant context returns no Tenant-owned rows. Do not use FindAsync for Tenant-owned lookups; use LINQ queries. IgnoreQueryFilters is reserved for reviewed system-wide operations. Contact visibility is enforced by the Contact query filter; no composite Contact/Activity FK is used.
- The Tenant migration preserves every distinct positive TenantId in the union of `cntContact` and `crmActivity`, using `Legacy Organization` for ID 1 and deterministic `Legacy Tenant <id>` placeholders for other IDs. It rejects non-positive IDs. Independent single-column FKs are added with `WITH NOCHECK`; they are enabled but untrusted until separately validated. Never add a composite Contact/Tenant FK.
- Tenant creation is intentionally unauthenticated only in the current development scope. Before production, require Platform Admin authorization and bind the selected Tenant to the authenticated principal. For local sample Tenant/Contact data, use only `database/scripts/dev-seed.sql`; it is idempotent and returns the generated IDs.
- Keep a dedicated runnable .http request file for each Tenant endpoint under src/CRM.Api/Requests/Tenants/.