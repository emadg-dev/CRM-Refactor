IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224130000_AddOnlineIndexes'
)
BEGIN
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
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224130000_AddOnlineIndexes'
)
BEGIN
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
END;
GO

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224130000_AddOnlineIndexes'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261224130000_AddOnlineIndexes', N'10.0.16');
END;
GO
