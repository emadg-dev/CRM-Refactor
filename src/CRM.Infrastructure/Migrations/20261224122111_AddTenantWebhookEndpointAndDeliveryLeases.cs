using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRM.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantWebhookEndpointAndDeliveryLeases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "LeaseToken",
                table: "ActivityDelivery",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LeaseUntil",
                table: "ActivityDelivery",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TenantWebhookEndpoint",
                columns: table => new
                {
                    TenantId = table.Column<int>(type: "int", nullable: false),
                    Url = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    AuthenticationType = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenantWebhookEndpoint", x => x.TenantId);
                    table.ForeignKey(
                        name: "FK_TenantWebhookEndpoint_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "TenantId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ActivityDelivery_DueRetries",
                table: "ActivityDelivery",
                columns: new[] { "Channel", "Status", "NextAttemptAt" },
                filter: "[Channel] = 2 AND [Status] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TenantWebhookEndpoint");

            migrationBuilder.DropIndex(
                name: "IX_ActivityDelivery_DueRetries",
                table: "ActivityDelivery");

            migrationBuilder.DropColumn(
                name: "LeaseToken",
                table: "ActivityDelivery");

            migrationBuilder.DropColumn(
                name: "LeaseUntil",
                table: "ActivityDelivery");
        }
    }
}
