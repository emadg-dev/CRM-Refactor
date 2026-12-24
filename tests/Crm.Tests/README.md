# CRM Automated Tests

## Prerequisites

- .NET 10 SDK.
- The isolated Docker Compose SQL Server database must be running and fully migrated.
- The isolated Docker Compose RabbitMQ service must be running for the live broker test.
- Never point integration tests at Production or a shared database.

The current test setup deliberately reuses the repository's isolated Compose services instead of starting Testcontainers for every test run.

## Configure integration tests (PowerShell)

Run from the repository root:

```powershell
$config = Get-Content "src/CRM.Api/appsettings.Development.json" -Raw | ConvertFrom-Json
$env:CRM_TEST_CONNECTION_STRING = $config.ConnectionStrings.Crm

$local = @{}
Get-Content ".env" | ForEach-Object {
    if ($_ -match '^\s*([^#=]+)=(.*)$') {
        $local[$matches[1].Trim()] = $matches[2].Trim()
    }
}

$env:CRM_TEST_RABBITMQ_HOST = "localhost"
$env:CRM_TEST_RABBITMQ_PORT = "5672"
$env:CRM_TEST_RABBITMQ_VHOST = "/"
$env:CRM_TEST_RABBITMQ_USERNAME = if ($local.ContainsKey("RABBITMQ_USERNAME")) { $local["RABBITMQ_USERNAME"] } else { "crm" }
$env:CRM_TEST_RABBITMQ_PASSWORD = if ($local.ContainsKey("RABBITMQ_PASSWORD")) { $local["RABBITMQ_PASSWORD"] } else { "crm-local-password" }
```

The script reads local ignored settings; do not print, commit or paste the resolved connection string or credentials.

## Run

```powershell
dotnet test CRM.slnx --verbosity minimal
```

Without CRM_TEST_CONNECTION_STRING, SQL Server integration tests are reported as skipped. Without the RabbitMQ variables, the live RabbitMQ test is skipped. Unit tests remain runnable without either service.

## Test isolation

- Unit tests cover canonicalization, hashing and URL syntax.
- EF Core InMemory is used only to verify global query-filter behavior. It is not used for relational guarantees.
- SQL Server integration tests use unique generated test records. Cleanup runs in finally blocks; the Webhook processor fixture also uses a rollback-only transaction.
- Notification transaction rollback is tested with a temporary SQL trigger scoped to the generated ActivityId. The trigger is removed during cleanup.
- The live RabbitMQ test publishes a uniquely identified event and waits for a dedicated test consumer before verifying Outbox.PublishedAt.
- xUnit test parallelization is disabled because multiple Outbox Publisher instances claim from the same shared Outbox table and would otherwise compete for test fixtures.
- Do not run these tests concurrently with another test process against the same Compose database.

## Current coverage boundaries

The automated suite covers Tenant filters, Activity idempotency and concurrent requests, Webhook response classification/retry/timeout, Notification deduplication and rollback/redelivery, Outbox publishing and a live RabbitMQ publish path.

Backfill/replay SQL scripts, migration acceptance against a simulated legacy database, broker Nack/outage recovery, multi-Publisher contention and the complete HTTP API-to-external-Webhook path still have separate manual verification or remain future automation work. See the repository-root TEST_PLAN.md for the detailed matrix and evidence.
