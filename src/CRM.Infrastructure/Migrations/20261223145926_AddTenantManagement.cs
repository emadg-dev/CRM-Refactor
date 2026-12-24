using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRM.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Tenants",
                columns: table => new
                {
                    TenantId = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tenants", x => x.TenantId);
                });

            // Preserve every tenant identifier already present in the legacy tables.
            // Names are placeholders because the legacy schema does not store tenant names.
            migrationBuilder.Sql("""
                IF EXISTS
                (
                    SELECT 1
                    FROM
                    (
                        SELECT TenantId FROM dbo.cntContact
                        UNION
                        SELECT TenantId FROM dbo.crmActivity
                    ) AS legacyTenants
                    WHERE TenantId <= 0
                )
                BEGIN
                    THROW 51001,
                        'Tenant migration blocked: legacy rows contain a non-positive TenantId. Correct those rows before retrying.',
                        1;
                END;

                SET IDENTITY_INSERT dbo.Tenants ON;

                BEGIN TRY
                    INSERT INTO dbo.Tenants (TenantId, Name, IsActive)
                    SELECT
                        legacyTenants.TenantId,
                        CASE
                            WHEN legacyTenants.TenantId = 1 THEN N'Legacy Organization'
                            ELSE CONCAT(N'Legacy Tenant ', legacyTenants.TenantId)
                        END,
                        1
                    FROM
                    (
                        SELECT TenantId FROM dbo.cntContact
                        UNION
                        SELECT TenantId FROM dbo.crmActivity
                    ) AS legacyTenants
                    WHERE NOT EXISTS
                    (
                        SELECT 1
                        FROM dbo.Tenants AS tenant
                        WHERE tenant.TenantId = legacyTenants.TenantId
                    );
                END TRY
                BEGIN CATCH
                    SET IDENTITY_INSERT dbo.Tenants OFF;
                    THROW;
                END CATCH;

                SET IDENTITY_INSERT dbo.Tenants OFF;
                """);

            // Existing rows were mapped to Tenants above. NOCHECK avoids scanning and
            // locking multi-million-row legacy tables during deployment. SQL Server
            // enforces these constraints for subsequent inserts and updates; the
            // constraints remain untrusted until explicitly validated and re-trusted.
            migrationBuilder.Sql("""
                ALTER TABLE [dbo].[cntContact] WITH NOCHECK
                    ADD CONSTRAINT [FK_cntContact_Tenants_TenantId]
                    FOREIGN KEY ([TenantId]) REFERENCES [dbo].[Tenants] ([TenantId]);

                ALTER TABLE [dbo].[crmActivity] WITH NOCHECK
                    ADD CONSTRAINT [FK_crmActivity_Tenants_TenantId]
                    FOREIGN KEY ([TenantId]) REFERENCES [dbo].[Tenants] ([TenantId]);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE [dbo].[crmActivity]
                    DROP CONSTRAINT [FK_crmActivity_Tenants_TenantId];

                ALTER TABLE [dbo].[cntContact]
                    DROP CONSTRAINT [FK_cntContact_Tenants_TenantId];
                """);

            migrationBuilder.DropTable(name: "Tenants");

            migrationBuilder.Sql("""
                IF EXISTS
                (
                    SELECT 1
                    FROM sys.indexes
                    WHERE object_id = OBJECT_ID(N'dbo.cntContact')
                      AND name = N'IX_cntContact_TenantId'
                )
                BEGIN
                    DROP INDEX [IX_cntContact_TenantId] ON [dbo].[cntContact];
                END;
                """);
        }
    }
}
