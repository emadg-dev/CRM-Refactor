using System.Diagnostics;
using System.Text.Json;
using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit.Abstractions;

namespace CRM.Tests;

public sealed class LegacyMigrationRehearsalSqlServerTests(ITestOutputHelper output)
{
    private const int LegacyActivityCount = 50_000;
    private const int BatchSize = 500;

    [SqlServerFact]
    public async Task LegacySchemaMigrationAndBackfill_HandleLargeDatasetAndConcurrentNewApiWrites()
    {
        await using var database = await LegacyDatabase.CreateAsync();
        var options = database.CreateOptions();

        await database.CreateLegacySchemaAndSeedAsync(LegacyActivityCount);
        var migrationTimer = Stopwatch.StartNew();
        await using (var migrate = new CrmDbContext(options))
            await migrate.Database.MigrateAsync();
        migrationTimer.Stop();

        long activityCount;
        int tenantCount;
        await using (var verify = new CrmDbContext(options))
        {
            activityCount = await verify.Database.SqlQueryRaw<long>(
                "SELECT COUNT_BIG(*) AS [Value] FROM dbo.crmActivity").SingleAsync();
            tenantCount = await verify.Database.SqlQueryRaw<int>(
                "SELECT COUNT(*) AS [Value] FROM dbo.Tenants").SingleAsync();
        }

        Assert.Equal(LegacyActivityCount, activityCount);
        Assert.Equal(1, tenantCount);

        var runId = Guid.NewGuid();
        var backfillTimer = Stopwatch.StartNew();
        var concurrentWriter = InsertNewApiActivityAfterFirstBackfillBatchAsync(options, runId);
        await database.ExecuteBackfillAsync(runId, BatchSize);
        var newApiActivityId = await concurrentWriter;
        backfillTimer.Stop();

        long deliveryCount;
        long doneCount;
        long legacyUnknownCount;
        long checkpointCount;
        await using (var verify = new CrmDbContext(options))
        {
            deliveryCount = await verify.Database.SqlQueryRaw<long>(
                "SELECT COUNT_BIG(*) AS [Value] FROM dbo.ActivityDelivery").SingleAsync();
            doneCount = await verify.Database.SqlQueryRaw<long>(
                "SELECT COUNT_BIG(*) AS [Value] FROM dbo.ActivityDelivery WHERE Status = 1").SingleAsync();
            legacyUnknownCount = await verify.Database.SqlQueryRaw<long>(
                "SELECT COUNT_BIG(*) AS [Value] FROM dbo.ActivityDelivery WHERE Status = 3").SingleAsync();
            checkpointCount = await verify.Database.SqlQuery<long>(
                $"SELECT ProcessedActivityCount AS [Value] FROM dbo.ActivityDeliveryBackfillCheckpoint WHERE RunId = {runId}")
                .SingleAsync();

            var concurrentDeliveries = await verify.ActivityDeliveries.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(item => item.ActivityId == newApiActivityId)
                .ToArrayAsync();
            Assert.Equal(2, concurrentDeliveries.Length);
            Assert.All(concurrentDeliveries, item => Assert.Equal(DeliveryStatus.Pending, item.Status));
        }

        Assert.Equal((LegacyActivityCount * 2L) + 2, deliveryCount);
        Assert.Equal(LegacyActivityCount / 2L + LegacyActivityCount / 3L, doneCount);
        Assert.Equal((LegacyActivityCount * 2L) - doneCount, legacyUnknownCount);
        Assert.InRange(checkpointCount, LegacyActivityCount, LegacyActivityCount + 1);

        // A completed RunId is safe to rerun: it must not duplicate or downgrade deliveries.
        await database.ExecuteBackfillAsync(runId, BatchSize);
        await using (var verify = new CrmDbContext(options))
        {
            Assert.Equal(deliveryCount, await verify.Database.SqlQueryRaw<long>(
                "SELECT COUNT_BIG(*) AS [Value] FROM dbo.ActivityDelivery").SingleAsync());
            Assert.Equal(2, await verify.ActivityDeliveries.IgnoreQueryFilters()
                .CountAsync(item => item.ActivityId == newApiActivityId));
        }

        output.WriteLine("Legacy migration rehearsal results:");
        output.WriteLine($"Legacy activities migrated: {activityCount:N0}");
        output.WriteLine($"Tenant rows preserved: {tenantCount:N0}");
        output.WriteLine($"EF migration duration: {migrationTimer.Elapsed}");
        output.WriteLine($"Backfill duration (batch size {BatchSize}): {backfillTimer.Elapsed}");
        output.WriteLine($"Delivery rows after concurrent new API write: {deliveryCount:N0}");
        output.WriteLine($"Done deliveries: {doneCount:N0}");
        output.WriteLine($"LegacyUnknown deliveries: {legacyUnknownCount:N0}");
        output.WriteLine($"Checkpoint processed activities: {checkpointCount:N0}");
        output.WriteLine("Completed RunId rerun: no duplicate rows; concurrent API Pending rows preserved.");
    }

    private static async Task<long> InsertNewApiActivityAfterFirstBackfillBatchAsync(
        DbContextOptions<CrmDbContext> options,
        Guid runId)
    {
        var deadline = DateTime.UtcNow.AddMinutes(2);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                await using var poll = new CrmDbContext(options);
                var processed = await poll.Database.SqlQuery<long>(
                    $"SELECT ProcessedActivityCount AS [Value] FROM dbo.ActivityDeliveryBackfillCheckpoint WHERE RunId = {runId}")
                    .SingleOrDefaultAsync();
                if (processed >= BatchSize)
                    break;
            }
            catch (SqlException exception) when (exception.Number == 208)
            {
                // The Backfill script has not created its checkpoint table yet.
            }

            await Task.Delay(20);
        }

        await using var db = new CrmDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync();

        var activity = new CrmActivity
        {
            TenantId = 1,
            ContactId = 1,
            Title = "Concurrent new API activity",
            RequestKey = "rehearsal-concurrent-" + Guid.NewGuid().ToString("N"),
            RequestHash = new string('A', 64)
        };
        db.Activities.Add(activity);
        await db.SaveChangesAsync();

        var eventId = Guid.NewGuid();
        var message = new ActivityCreatedV1(
            eventId, activity.Id, activity.TenantId, activity.ContactId,
            activity.Title, DateTime.UtcNow);
        db.ActivityDeliveries.AddRange(
            new ActivityDelivery
            {
                ActivityId = activity.Id,
                Channel = DeliveryChannel.Notification,
                Status = DeliveryStatus.Pending
            },
            new ActivityDelivery
            {
                ActivityId = activity.Id,
                Channel = DeliveryChannel.Webhook,
                Status = DeliveryStatus.Pending
            });
        db.OutboxMessages.Add(new OutboxMessage
        {
            EventId = eventId,
            ActivityId = activity.Id,
            EventType = "ActivityCreated.v1",
            Payload = JsonSerializer.Serialize(message)
        });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return activity.Id;
    }

    private sealed class LegacyDatabase : IAsyncDisposable
    {
        private readonly string _databaseConnectionString;
        private readonly string _masterConnectionString;

        private LegacyDatabase(string databaseConnectionString, string masterConnectionString)
        {
            _databaseConnectionString = databaseConnectionString;
            _masterConnectionString = masterConnectionString;
        }

        public DbContextOptions<CrmDbContext> CreateOptions() =>
            new DbContextOptionsBuilder<CrmDbContext>()
                .UseSqlServer(_databaseConnectionString, sql => sql.CommandTimeout(300))
                .Options;

        public static async Task<LegacyDatabase> CreateAsync()
        {
            var baseConnection = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")
                ?? throw new InvalidOperationException("CRM_TEST_CONNECTION_STRING is required.");
            var name = "CrmLegacyRehearsal_" + Guid.NewGuid().ToString("N");
            var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" };
            var target = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = name };

            await using (var connection = new SqlConnection(master.ConnectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = $"CREATE DATABASE [{name}]";
                await command.ExecuteNonQueryAsync();
            }

            return new LegacyDatabase(target.ConnectionString, master.ConnectionString);
        }

        public async Task CreateLegacySchemaAndSeedAsync(int count)
        {
            await using var connection = new SqlConnection(_databaseConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 300;
            command.CommandText = $"""
                CREATE TABLE dbo.cntContact
                (
                    Id BIGINT NOT NULL CONSTRAINT PK_cntContact PRIMARY KEY,
                    TenantId INT NOT NULL,
                    LastActivityAt DATETIME2 NULL
                );

                CREATE TABLE dbo.crmActivity
                (
                    Id BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_crmActivity PRIMARY KEY,
                    TenantId INT NOT NULL,
                    ContactId BIGINT NOT NULL,
                    Title NVARCHAR(200) NOT NULL,
                    CreatedAt DATETIME2 NOT NULL CONSTRAINT DF_crmActivity_CreatedAt DEFAULT SYSUTCDATETIME(),
                    WebhookSent BIT NOT NULL,
                    NotificationCreated BIT NOT NULL
                );

                INSERT dbo.cntContact (Id, TenantId, LastActivityAt)
                VALUES (1, 1, NULL);

                WITH SourceRows AS
                (
                    SELECT TOP ({count})
                        ROW_NUMBER() OVER (ORDER BY a.object_id, b.object_id) AS RowNumber
                    FROM sys.all_objects AS a
                    CROSS JOIN sys.all_objects AS b
                )
                INSERT dbo.crmActivity
                    (TenantId, ContactId, Title, CreatedAt, WebhookSent, NotificationCreated)
                SELECT
                    1,
                    1,
                    CONCAT(N'Legacy activity ', RowNumber),
                    DATEADD(SECOND, -CONVERT(INT, RowNumber % 86400), SYSUTCDATETIME()),
                    CASE WHEN RowNumber % 3 = 0 THEN 1 ELSE 0 END,
                    CASE WHEN RowNumber % 2 = 0 THEN 1 ELSE 0 END
                FROM SourceRows;
                """;
            await command.ExecuteNonQueryAsync();
        }

        public async Task ExecuteBackfillAsync(Guid runId, int batchSize)
        {
            var scriptPath = Path.Combine(AppContext.BaseDirectory, "Scripts", "BackfillActivityDeliveries.sql");
            var script = await File.ReadAllTextAsync(scriptPath);
            script = script
                .Replace("DECLARE @ApplyChanges bit = 0;", "DECLARE @ApplyChanges bit = 1;", StringComparison.Ordinal)
                .Replace("DECLARE @BatchSize int = 500;", $"DECLARE @BatchSize int = {batchSize};", StringComparison.Ordinal)
                .Replace(
                    "DECLARE @RunId uniqueidentifier = 'B7D9D9F0-75C4-4B12-A7CF-7EDE9F41D811';",
                    $"DECLARE @RunId uniqueidentifier = '{runId:D}';",
                    StringComparison.Ordinal);

            await using var connection = new SqlConnection(_databaseConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 300;
            command.CommandText = script;
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = new SqlConnection(_masterConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 60;
            command.CommandText = $"ALTER DATABASE [{new SqlConnectionStringBuilder(_databaseConnectionString).InitialCatalog}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{new SqlConnectionStringBuilder(_databaseConnectionString).InitialCatalog}];";
            await command.ExecuteNonQueryAsync();
        }
    }
}
