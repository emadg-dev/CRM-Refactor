using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRM.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOnlineIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // This migration contains only idempotent, non-transactional online index
            // operations. A partial failure can therefore be safely retried. ONLINE=ON
            // requires an edition/tier that supports online index operations (SQL Server
            // Developer/Enterprise or supported Azure SQL tiers); validate this before
            // deployment. Unsupported editions must use a planned offline-index window.
            migrationBuilder.Sql(
                """
                IF NOT EXISTS
                (
                    SELECT 1 FROM sys.indexes
                    WHERE object_id = OBJECT_ID(N'dbo.cntContact')
                      AND name = N'IX_cntContact_TenantId'
                )
                BEGIN
                    CREATE NONCLUSTERED INDEX [IX_cntContact_TenantId]
                        ON [dbo].[cntContact] ([TenantId])
                        WITH (ONLINE = ON);
                END;
                """,
                suppressTransaction: true);

            migrationBuilder.Sql(
                """
                IF NOT EXISTS
                (
                    SELECT 1 FROM sys.indexes
                    WHERE object_id = OBJECT_ID(N'dbo.crmActivity')
                      AND name = N'UX_crmActivity_TenantId_RequestKey'
                )
                BEGIN
                    CREATE UNIQUE NONCLUSTERED INDEX [UX_crmActivity_TenantId_RequestKey]
                        ON [dbo].[crmActivity] ([TenantId], [RequestKey])
                        WHERE [RequestKey] IS NOT NULL
                        WITH (ONLINE = ON);
                END;
                """,
                suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS
                (
                    SELECT 1 FROM sys.indexes
                    WHERE object_id = OBJECT_ID(N'dbo.crmActivity')
                      AND name = N'UX_crmActivity_TenantId_RequestKey'
                )
                    DROP INDEX [UX_crmActivity_TenantId_RequestKey] ON [dbo].[crmActivity];
                IF EXISTS
                (
                    SELECT 1 FROM sys.indexes
                    WHERE object_id = OBJECT_ID(N'dbo.cntContact')
                      AND name = N'IX_cntContact_TenantId'
                )
                    DROP INDEX [IX_cntContact_TenantId] ON [dbo].[cntContact];
                """);
        }
    }
}
