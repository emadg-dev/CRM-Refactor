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

            migrationBuilder.Sql("""
                IF EXISTS
                (
                    SELECT 1
                    FROM
                    (
                        SELECT TenantId FROM dbo.cntContact
                        UNION
                        SELECT TenantId FROM dbo.crmActivity
                    ) AS existingTenants
                    WHERE existingTenants.TenantId = 1
                )
                AND NOT EXISTS (SELECT 1 FROM dbo.Tenants WHERE TenantId = 1)
                BEGIN
                    IF EXISTS
                    (
                        SELECT 1
                        FROM
                        (
                            SELECT TenantId FROM dbo.cntContact
                            UNION
                            SELECT TenantId FROM dbo.crmActivity
                        ) AS existingTenants
                        WHERE existingTenants.TenantId <> 1
                    )
                    BEGIN
                        THROW 51001,
                            'Tenant migration blocked: legacy rows reference more than TenantId=1. Reconcile all legacy TenantIds explicitly before retrying.',
                            1;
                    END;

                    SET IDENTITY_INSERT dbo.Tenants ON;

                    INSERT INTO dbo.Tenants (TenantId, Name, IsActive)
                    VALUES (1, N'Legacy Organization', 1);

                    SET IDENTITY_INSERT dbo.Tenants OFF;
                END;
                """);
            migrationBuilder.Sql("""
                IF EXISTS
                (
                    SELECT 1
                    FROM dbo.cntContact AS contact
                    LEFT JOIN dbo.Tenants AS tenant ON tenant.TenantId = contact.TenantId
                    WHERE tenant.TenantId IS NULL
                )
                OR EXISTS
                (
                    SELECT 1
                    FROM dbo.crmActivity AS activity
                    LEFT JOIN dbo.Tenants AS tenant ON tenant.TenantId = activity.TenantId
                    WHERE tenant.TenantId IS NULL
                )
                BEGIN
                    THROW 51000,
                        'Tenant migration blocked: existing Contacts or Activities reference TenantIds that do not exist in dbo.Tenants. Register or reconcile those Tenants explicitly before retrying.',
                        1;
                END;
                """);
            migrationBuilder.CreateIndex(
                name: "IX_cntContact_TenantId",
                table: "cntContact",
                column: "TenantId");

            migrationBuilder.AddForeignKey(
                name: "FK_cntContact_Tenants_TenantId",
                table: "cntContact",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "TenantId");

            migrationBuilder.AddForeignKey(
                name: "FK_crmActivity_Tenants_TenantId",
                table: "crmActivity",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "TenantId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_cntContact_Tenants_TenantId",
                table: "cntContact");

            migrationBuilder.DropForeignKey(
                name: "FK_crmActivity_Tenants_TenantId",
                table: "crmActivity");

            migrationBuilder.DropTable(
                name: "Tenants");

            migrationBuilder.DropIndex(
                name: "IX_cntContact_TenantId",
                table: "cntContact");
        }
    }
}
