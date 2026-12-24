using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRM.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MakeRequestKeyCaseSensitive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The index is created by the final online-index migration. This drop is
            // conditional so the migration remains safe on a fresh legacy database.
            migrationBuilder.Sql("""
                IF EXISTS
                (
                    SELECT 1 FROM sys.indexes
                    WHERE object_id = OBJECT_ID(N'dbo.crmActivity')
                      AND name = N'UX_crmActivity_TenantId_RequestKey'
                )
                    DROP INDEX [UX_crmActivity_TenantId_RequestKey] ON [dbo].[crmActivity];
                """);

            // Use raw SQL so EF does not implicitly drop an index that is intentionally
            // created later by AddOnlineIndexes. No index exists on this column yet.
            migrationBuilder.Sql("""
                ALTER TABLE [dbo].[crmActivity]
                    ALTER COLUMN [RequestKey] NVARCHAR(200)
                    COLLATE Latin1_General_100_BIN2 NULL;
                """);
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
                """);

            migrationBuilder.Sql("""
                ALTER TABLE [dbo].[crmActivity]
                    ALTER COLUMN [RequestKey] NVARCHAR(200) NULL;
                """);

            // Restore the previous case-insensitive unique index for a full rollback.
            migrationBuilder.CreateIndex(
                name: "UX_crmActivity_TenantId_RequestKey",
                table: "crmActivity",
                columns: new[] { "TenantId", "RequestKey" },
                unique: true,
                filter: "[RequestKey] IS NOT NULL");
        }
    }
}
