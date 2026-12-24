using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace CRM.Tests;

public sealed class IdempotentMigrationScriptSqlServerTests
{
    [SqlServerFact]
    public async Task AllMigrationsScript_CanBeAppliedTwiceToAnEmptyDatabase()
    {
        var baseConnectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")
            ?? throw new InvalidOperationException("CRM_TEST_CONNECTION_STRING is required.");
        var databaseName = "CrmIdempotentScript_" + Guid.NewGuid().ToString("N");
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

            var script = await File.ReadAllTextAsync(Path.Combine(
                AppContext.BaseDirectory, "Scripts", "All_Migrations_Idempotent.sql"));
            await ExecuteScriptAsync(databaseBuilder.ConnectionString, script);
            await ExecuteScriptAsync(databaseBuilder.ConnectionString, script);

            await using var verify = new SqlConnection(databaseBuilder.ConnectionString);
            await verify.OpenAsync();

            Assert.Equal(7, await ExecuteScalarAsync(verify,
                "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory"));
            Assert.Equal(4, await ExecuteScalarAsync(verify, """
                SELECT COUNT(*)
                FROM sys.indexes
                WHERE name IN
                (
                    N'IX_cntContact_TenantId',
                    N'UX_crmActivity_TenantId_RequestKey',
                    N'IX_ActivityDelivery_DueRetries',
                    N'IX_ActivityDelivery_NotificationDueRetries'
                );
                """));
            Assert.Equal(2, await ExecuteScalarAsync(verify, """
                SELECT COUNT(*)
                FROM sys.foreign_keys
                WHERE name IN (N'FK_cntContact_Tenants_TenantId', N'FK_crmActivity_Tenants_TenantId')
                  AND is_disabled = 0
                  AND is_not_trusted = 1;
                """));
            Assert.Equal(0, await ExecuteScalarAsync(verify, """
                SELECT COUNT(*)
                FROM sys.foreign_keys
                WHERE parent_object_id = OBJECT_ID(N'dbo.crmActivity')
                  AND referenced_object_id = OBJECT_ID(N'dbo.cntContact');
                """));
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

    private static async Task ExecuteScriptAsync(string connectionString, string script)
    {
        var batches = Regex.Split(script, @"^[\t\r ]*GO[\t\r ]*(?:--.*)?$",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        foreach (var batch in batches)
        {
            if (string.IsNullOrWhiteSpace(batch))
                continue;

            await using var command = connection.CreateCommand();
            command.CommandTimeout = 300;
            command.CommandText = batch;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task<int> ExecuteScalarAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return Convert.ToInt32(value);
    }
}