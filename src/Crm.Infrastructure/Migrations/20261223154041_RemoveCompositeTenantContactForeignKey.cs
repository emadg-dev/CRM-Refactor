using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRM.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveCompositeTenantContactForeignKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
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

            migrationBuilder.CreateIndex(
                name: "IX_crmActivity_ContactId",
                table: "crmActivity",
                column: "ContactId");

            migrationBuilder.AddForeignKey(
                name: "FK_crmActivity_cntContact_ContactId",
                table: "crmActivity",
                column: "ContactId",
                principalTable: "cntContact",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_crmActivity_cntContact_ContactId",
                table: "crmActivity");

            migrationBuilder.DropIndex(
                name: "IX_crmActivity_ContactId",
                table: "crmActivity");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_cntContact_Id_TenantId",
                table: "cntContact",
                columns: new[] { "Id", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_crmActivity_ContactId_TenantId",
                table: "crmActivity",
                columns: new[] { "ContactId", "TenantId" });

            migrationBuilder.AddForeignKey(
                name: "FK_crmActivity_cntContact_ContactId_TenantId",
                table: "crmActivity",
                columns: new[] { "ContactId", "TenantId" },
                principalTable: "cntContact",
                principalColumns: new[] { "Id", "TenantId" });
        }
    }
}
