# CRM Refactor

A .NET 10 reference implementation for safely refactoring the legacy CRM Activity workflow. Activity registration is synchronous and transactional; Notification and Webhook side effects are delivered asynchronously through a SQL Server Outbox and RabbitMQ.

## Stack

- .NET 10, ASP.NET Core and EF Core 10
- SQL Server 2022 (Developer for local development)
- RabbitMQ 4 with the MassTransit RabbitMQ transport
- A dedicated .NET Worker for Outbox publishing and delivery recovery
- xUnit with SQL Server and RabbitMQ integration tests

## Repository layout

| Path | Responsibility |
|---|---|
| `src/CRM.Core` | Domain entities, contracts and enums |
| `src/CRM.Infrastructure` | `CrmDbContext`, EF configurations and migrations |
| `src/CRM.Api` | Tenant resolution and HTTP endpoints |
| `src/CRM.Worker` | Outbox Publisher, Notification and Webhook consumers, durable retry schedulers |
| `src/CRM.Migrator` | One-shot EF migration runner used by Compose |
| `tests/CRM.Tests` | Unit, SQL Server and RabbitMQ integration tests |
| `database/scripts` | Development seed, generated idempotent migration scripts, Backfill and controlled resolution scripts |
| `TEST_PLAN.md` | Automated coverage, local acceptance evidence and migration rehearsal results |

## Prerequisites

- Git
- Docker Desktop with Docker Compose v2
- .NET 10 SDK (for local build and tests)
- Optional: `sqlcmd` if you prefer running the development seed or generated SQL scripts from the host

## Local development with Docker Compose

1. Copy `.env.example` to `.env` in the repository root.
2. Replace `SA_PASSWORD` and `RABBITMQ_PASSWORD` with strong local-only values. Never commit `.env`.
3. Validate the Compose configuration and start the stack:

   ```powershell
   docker compose config --quiet
   docker compose up --build -d
   docker compose ps
   ```

4. Follow startup and migration logs:

   ```powershell
   docker compose logs -f migrator
   docker compose logs -f api
   docker compose logs -f worker
   ```

   The `db-init` service creates an empty `Crm` database. The one-shot `migrator` applies all pending EF migrations before the API and Worker start. The API is available at `http://localhost:8080`; the Development OpenAPI document is `http://localhost:8080/openapi/v1.json`.

   Host ports are SQL Server `1434`, RabbitMQ AMQP `5672`, RabbitMQ Management UI `15672`, and API HTTP `8080`. Containers use service DNS names and internal ports (`sqlserver:1433`, `rabbitmq:5672`), not `localhost`.

5. Create the local development Tenant and Contact only through `database/scripts/dev-seed.sql`. The script is idempotent and prints the TenantId and ContactId to use in the request file. With `sqlcmd` installed on the host:

   ```powershell
   $env:SQLCMDPASSWORD = "<SA_PASSWORD from .env>"
   sqlcmd -S localhost,1434 -U sa -C -d Crm -b -i database/scripts/dev-seed.sql
   Remove-Item Env:SQLCMDPASSWORD
   ```

   Do not add startup seeding or create sample Tenant/Contact rows manually. The seed script is for the isolated Compose development database only.

6. Register an Activity using `src/CRM.Api/Requests/Activities/register-activity.http`. Set its `tenantId` and `contactId` variables to the values returned by the seed script. The endpoint requires `X-Tenant-Id` and a case-sensitive `Idempotency-Key`.

### Useful Compose commands

```powershell
docker compose logs -f worker
docker compose restart worker
docker compose down
```

`docker compose down` preserves the named SQL Server and RabbitMQ volumes. `docker compose down -v` deletes those volumes and is destructive; do not use it unless you intentionally want to reset the local databases.

## Build and test

Build the solution locally:

```powershell
dotnet restore CRM.slnx
dotnet build CRM.slnx -c Release
```

The full integration suite requires the Compose SQL Server and RabbitMQ services. Set these environment variables in the test process (use the credentials from `.env`):

```powershell
$env:CRM_TEST_CONNECTION_STRING = "Server=localhost,1434;Database=Crm;User Id=sa;Password=<SA_PASSWORD>;TrustServerCertificate=True;Encrypt=False"
$env:CRM_TEST_RABBITMQ_HOST = "localhost"
$env:CRM_TEST_RABBITMQ_PORT = "5672"
$env:CRM_TEST_RABBITMQ_VHOST = "/"
$env:CRM_TEST_RABBITMQ_USERNAME = "<RABBITMQ_USERNAME>"
$env:CRM_TEST_RABBITMQ_PASSWORD = "<RABBITMQ_PASSWORD>"
```

Stop the Compose Worker before running tests: its live Outbox Publisher would otherwise compete with test-owned Outbox rows and can make the two-publisher concurrency test time out. Restart the Worker after the test run. GitHub Actions provisions SQL Server and RabbitMQ without starting the application Worker.

```powershell
docker compose stop worker
dotnet test CRM.slnx -c Release
docker compose start worker
```

Infrastructure-dependent tests are skipped when their required test connection variables are absent. A full acceptance run must provide both SQL Server and RabbitMQ settings and report zero skipped tests. Tests use unique data or temporary databases and clean up their fixtures.

## Migrations and legacy Backfill

- For the local Compose stack, use the `migrator` service; it applies the current EF migration chain with a 300-second SQL command timeout.
- `database/scripts/All_Migrations_Idempotent.sql` is the generated idempotent SQL alternative for a manually controlled deployment. Do not run it in addition to the Migrator for the same deployment.
- Before a real legacy migration, confirm the target server/database, inspect the actual legacy schema, take and verify a restorable backup, and test against a representative copy. The Baseline migration conditionally creates simplified legacy tables when absent; it does not validate an existing schema.
- The Tenant migration preserves every distinct positive TenantId found in either `dbo.cntContact` or `dbo.crmActivity`. It creates placeholder Tenant records and adds independent single-column foreign keys with `WITH NOCHECK`; those constraints are enabled but untrusted until separately validated. No composite Contact/Tenant foreign key is used.
- Large indexes are created in separate migrations with `ONLINE = ON`. SQL Server Developer/Enterprise and supported Azure SQL tiers support online index creation; other editions require a planned offline-index window.
- For Backfill, first inspect and edit `@ApplyChanges`, `@BatchSize` and `@RunId` in `database/scripts/BackfillActivityDeliveries.sql`. The default is dry-run. Use the same RunId to resume an interrupted run. A completed RunId still performs the independent LegacyUnknown-to-Done reconciliation when a legacy flag has since become true. Use a new RunId when a fresh full scan is needed to discover Activities added after the previous checkpoint.
- Before the final Backfill, drain and stop every legacy API writer as well as every legacy delivery dispatcher, then wait for in-flight transactions to finish. Stopping only the dispatcher is insufficient: an old API instance can still create a legacy Activity after the final scan.
- Keep the new Worker stopped until the final Backfill and LegacyUnknown review are complete. Disabling only Outbox publishing is insufficient because the retry schedulers run independently. Never run old and new dispatchers concurrently. Keep legacy flags until reconciliation is reviewed and signed off.
- `database/scripts/ResolveLegacyActivityDeliveries.sql` is for explicitly reviewed MarkDone or Resend decisions only. LegacyUnknown is never resent automatically.

## Runtime behavior

- Activity registration commits the Activity, Contact timestamp update, two channel-specific Delivery rows and one Outbox event in one SQL transaction.
- The Outbox Publisher waits for RabbitMQ startup and marks an event published only after broker confirmation.
- Notification recovery polls published Outbox events and can complete Pending Notification deliveries without RabbitMQ redelivery.
- Webhook recovery uses persisted retry times and leases. A missing or disabled Tenant endpoint produces `Skipped`, not `Failed`.
- Outbox cleanup is disabled by default in Compose. The 30-day retention value is an initial implementation default and requires operational approval before cleanup is enabled.

## Important limitations before production

- `X-Tenant-Id` selects a Tenant; it is not authentication or authorization. Tenant management and Webhook settings must not be publicly exposed until authorization is implemented.
- The current Webhook authentication type is `None`. A future credential design must use a secure secret store.
- Loopback, private IPv4/IPv6 and internal hostnames are intentionally accepted as Tenant-configured destinations. URL syntax validation and disabled redirects do not fully prevent SSRF; enforce outbound network egress restrictions and an approved destination policy at the deployment boundary.
- Delivery is at-least-once, not exactly-once. Consumers and receiving Webhook systems must deduplicate using `X-Event-Id`.
- The Tenant foreign keys added with `WITH NOCHECK` require a separately planned trust-validation operation after legacy data has been verified.
- No production database has been migrated or used for the integration test results in this repository.

See [ARCHITECTURE.md](ARCHITECTURE.md) for the architecture decisions and [TEST_PLAN.md](TEST_PLAN.md) for the automated coverage, acceptance evidence and legacy migration rehearsal results.