using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CRM.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationRetryIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Notification recovery scans this filtered index on every scheduler poll.
            // Build online where the SQL Server edition/tier supports it; this operation
            // is idempotent and non-transactional so a failed deployment can be retried.
            migrationBuilder.Sql(
                """
                IF NOT EXISTS
                (
                    SELECT 1 FROM sys.indexes
                    WHERE object_id = OBJECT_ID(N'dbo.ActivityDelivery')
                      AND name = N'IX_ActivityDelivery_NotificationDueRetries'
                )
                BEGIN
                    CREATE NONCLUSTERED INDEX [IX_ActivityDelivery_NotificationDueRetries]
                        ON [dbo].[ActivityDelivery] ([NextAttemptAt], [ActivityId])
                        WHERE [Channel] = 1 AND [Status] = 0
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
                    WHERE object_id = OBJECT_ID(N'dbo.ActivityDelivery')
                      AND name = N'IX_ActivityDelivery_NotificationDueRetries'
                )
                    DROP INDEX [IX_ActivityDelivery_NotificationDueRetries] ON [dbo].[ActivityDelivery];
                """);
        }
    }
}