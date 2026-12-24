using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRM.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantScopedQueryIsolationAndContactConstraint : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_cntContact_Id_TenantId",
                table: "cntContact",
                columns: new[] { "Id", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_crmActivity_ContactId_TenantId",
                table: "crmActivity",
                columns: new[] { "ContactId", "TenantId" });

            migrationBuilder.Sql("""
                IF EXISTS
                (
                    SELECT 1
                    FROM dbo.crmActivity AS activity
                    LEFT JOIN dbo.cntContact AS contact
                        ON contact.Id = activity.ContactId
                       AND contact.TenantId = activity.TenantId
                    WHERE contact.Id IS NULL
                )
                BEGIN
                    THROW 51002,
                        'Tenant isolation migration blocked: one or more Activities reference a missing Contact or a Contact from another Tenant.',
                        1;
                END;
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_crmActivity_cntContact_ContactId_TenantId",
                table: "crmActivity",
                columns: new[] { "ContactId", "TenantId" },
                principalTable: "cntContact",
                principalColumns: new[] { "Id", "TenantId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_crmActivity_cntContact_ContactId_TenantId",
                table: "crmActivity");

            migrationBuilder.DropIndex(
                name: "IX_crmActivity_ContactId_TenantId",
                table: "crmActivity");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_cntContact_Id_TenantId",
                table: "cntContact");
        }
    }
}
