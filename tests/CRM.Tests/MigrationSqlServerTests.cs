using CRM.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CRM.Tests;

public sealed class MigrationSqlServerTests
{
    [SqlServerFact]
    public async Task MigrateAsync_RejectsNonPositiveLegacyTenantIdsAndRollsBack()
    {
        var baseConnectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")
            ?? throw new InvalidOperationException("CRM_TEST_CONNECTION_STRING is required.");
        var databaseName = "CrmMigrationInvalidTenant_" + Guid.NewGuid().ToString("N");
        var masterBuilder = new SqlConnectionStringBuilder(baseConnectionString)
        {
            InitialCatalog = "master"
        };
        var databaseBuilder = new SqlConnectionStringBuilder(baseConnectionString)
        {
            InitialCatalog = databaseName
        };
        var databaseCreated = false;

        try
        {
            await using (var master = new SqlConnection(masterBuilder.ConnectionString))
            {
                await master.OpenAsync();
                await using var create = master.CreateCommand();
                create.CommandText = $"CREATE DATABASE [{databaseName}]";
                await create.ExecuteNonQueryAsync();
                databaseCreated = true;
            }

            var options = new DbContextOptionsBuilder<CrmDbContext>()
                .UseSqlServer(databaseBuilder.ConnectionString, sql => sql.CommandTimeout(300))
                .Options;

            await using var db = new CrmDbContext(options);
            await db.Database.MigrateAsync("20261222172147_Baseline");
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO dbo.cntContact (Id, TenantId, LastActivityAt) VALUES (1001, 0, NULL);");

            var exception = await Assert.ThrowsAsync<SqlException>(() => db.Database.MigrateAsync());
            Assert.Equal(51001, exception.Number);

            var tenantTableExists = await db.Database.SqlQueryRaw<int>(
                "SELECT COUNT(*) AS [Value] FROM sys.tables WHERE name = N'Tenants'")
                .SingleAsync();
            Assert.Equal(0, tenantTableExists);

            var tenantMigrationApplied = await db.Database.SqlQueryRaw<int>(
                "SELECT COUNT(*) AS [Value] FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'20261223145926_AddTenantManagement'")
                .SingleAsync();
            Assert.Equal(0, tenantMigrationApplied);
        }
        finally
        {
            if (databaseCreated)
            {
                await using var master = new SqlConnection(masterBuilder.ConnectionString);
                await master.OpenAsync();
                await using var drop = master.CreateCommand();
                drop.CommandText = $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];";
                await drop.ExecuteNonQueryAsync();
            }
        }
    }
    [SqlServerFact]
    public async Task MigrateAsync_PreservesAllLegacyTenants_AndCreatesExpectedSchema()
    {
        var baseConnectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")
            ?? throw new InvalidOperationException("CRM_TEST_CONNECTION_STRING is required.");
        var databaseName = "CrmMigrationTests_" + Guid.NewGuid().ToString("N");
        var masterBuilder = new SqlConnectionStringBuilder(baseConnectionString)
        {
            InitialCatalog = "master"
        };
        var databaseBuilder = new SqlConnectionStringBuilder(baseConnectionString)
        {
            InitialCatalog = databaseName
        };
        var databaseCreated = false;

        try
        {
            await using (var master = new SqlConnection(masterBuilder.ConnectionString))
            {
                await master.OpenAsync();
                await using var create = master.CreateCommand();
                create.CommandText = $"CREATE DATABASE [{databaseName}]";
                await create.ExecuteNonQueryAsync();
                databaseCreated = true;
            }

            var options = new DbContextOptionsBuilder<CrmDbContext>()
                .UseSqlServer(
                    databaseBuilder.ConnectionString,
                    sql => sql.CommandTimeout(300))
                .Options;

            await using (var db = new CrmDbContext(options))
            {
                // Build the legacy schema first, then seed data as it exists before
                // Tenant management is introduced. Tenant 5 appears only on Contacts,
                // while tenant 7 appears only on Activities; preserve both independently.
                await db.Database.MigrateAsync("20261222172147_Baseline");

                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO dbo.cntContact (Id, TenantId, LastActivityAt)
                    VALUES
                        (1001, 1, NULL),
                        (1002, 2, NULL),
                        (1003, 5, NULL);

                    INSERT INTO dbo.crmActivity
                        (TenantId, ContactId, Title, WebhookSent, NotificationCreated)
                    VALUES
                        (1, 1001, N'Legacy tenant one', 0, 0),
                        (2, 1002, N'Legacy tenant two', 0, 0),
                        (7, 1003, N'Legacy tenant seven', 0, 0);
                    """);

                await db.Database.MigrateAsync();

                Assert.Empty(await db.Database.GetPendingMigrationsAsync());

                var expectedTenantIds = new[] { 1, 2, 5, 7 };
                var actualTenantIds = await db.Database.SqlQueryRaw<int>(
                    "SELECT TenantId AS [Value] FROM dbo.Tenants ORDER BY TenantId")
                    .ToArrayAsync();

                Assert.Equal(expectedTenantIds, actualTenantIds);

                var expectedTables = new[]
                {
                    "Tenants",
                    "cntContact",
                    "crmActivity",
                    "ActivityDelivery",
                    "OutboxMessage",
                    "Notification",
                    "TenantWebhookEndpoint"
                };

                foreach (var table in expectedTables)
                {
                    var exists = await db.Database.SqlQuery<int>(
                        $"SELECT COUNT(*) AS [Value] FROM sys.tables WHERE [name] = {table}")
                        .SingleAsync();
                    Assert.Equal(1, exists);
                }

                var onlineIndexes = await db.Database.SqlQueryRaw<int>(
                    """
                    SELECT COUNT(*) AS [Value]
                    FROM sys.indexes
                    WHERE is_disabled = 0
                      AND
                      (
                          (object_id = OBJECT_ID(N'dbo.cntContact') AND name = N'IX_cntContact_TenantId' AND is_unique = 0)
                          OR
                          (object_id = OBJECT_ID(N'dbo.crmActivity') AND name = N'UX_crmActivity_TenantId_RequestKey' AND is_unique = 1)
                          OR
                          (object_id = OBJECT_ID(N'dbo.ActivityDelivery') AND name = N'IX_ActivityDelivery_NotificationDueRetries' AND is_unique = 0)
                      )
                    """)
                    .SingleAsync();

                Assert.Equal(3, onlineIndexes);
                var tenantForeignKeys = await db.Database.SqlQueryRaw<int>(
                    """
                    SELECT COUNT(*) AS [Value]
                    FROM sys.foreign_keys
                    WHERE name IN
                    (
                        N'FK_cntContact_Tenants_TenantId',
                        N'FK_crmActivity_Tenants_TenantId'
                    )
                      AND is_disabled = 0
                      AND is_not_trusted = 1
                    """)
                    .SingleAsync();

                Assert.Equal(2, tenantForeignKeys);

                var compositeContactForeignKeys = await db.Database.SqlQueryRaw<int>(
                    """
                    SELECT COUNT(*) AS [Value]
                    FROM
                    (
                        SELECT fk.object_id
                        FROM sys.foreign_keys AS fk
                        INNER JOIN sys.foreign_key_columns AS fkc
                            ON fkc.constraint_object_id = fk.object_id
                        WHERE fk.parent_object_id = OBJECT_ID(N'dbo.crmActivity')
                          AND fk.referenced_object_id = OBJECT_ID(N'dbo.cntContact')
                        GROUP BY fk.object_id
                        HAVING COUNT(*) > 1
                    ) AS compositeForeignKeys
                    """)
                    .SingleAsync();

                Assert.Equal(0, compositeContactForeignKeys);

                var legacyActivityCount = await db.Database.SqlQueryRaw<int>(
                    "SELECT COUNT(*) AS [Value] FROM dbo.crmActivity")
                    .SingleAsync();

                Assert.Equal(3, legacyActivityCount);
            }
        }
        finally
        {
            if (databaseCreated)
            {
                await using var master = new SqlConnection(masterBuilder.ConnectionString);
                await master.OpenAsync();
                await using var drop = master.CreateCommand();
                drop.CommandText = $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];";
                await drop.ExecuteNonQueryAsync();
            }
        }
    }
}
