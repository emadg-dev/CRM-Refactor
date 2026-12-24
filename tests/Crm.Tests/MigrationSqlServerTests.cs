using CRM.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Crm.Tests;

public sealed class MigrationSqlServerTests
{
    [SqlServerFact]
    public async Task MigrateAsync_CreatesFreshSchemaWithoutCompositeActivityContactForeignKey()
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
                .UseSqlServer(databaseBuilder.ConnectionString)
                .Options;

            await using (var db = new CrmDbContext(options))
            {
                await db.Database.MigrateAsync();

                Assert.Empty(await db.Database.GetPendingMigrationsAsync());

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
