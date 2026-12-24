IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224164555_AddNotificationRetryIndex'
)
BEGIN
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
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224164555_AddNotificationRetryIndex'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261224164555_AddNotificationRetryIndex', N'10.0.16');
END;
GO
