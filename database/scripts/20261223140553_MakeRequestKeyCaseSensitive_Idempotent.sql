BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223140553_MakeRequestKeyCaseSensitive'
)
BEGIN
    IF EXISTS
    (
        SELECT 1 FROM sys.indexes
        WHERE object_id = OBJECT_ID(N'dbo.crmActivity')
          AND name = N'UX_crmActivity_TenantId_RequestKey'
    )
        DROP INDEX [UX_crmActivity_TenantId_RequestKey] ON [dbo].[crmActivity];
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223140553_MakeRequestKeyCaseSensitive'
)
BEGIN
    ALTER TABLE [dbo].[crmActivity]
        ALTER COLUMN [RequestKey] NVARCHAR(200)
        COLLATE Latin1_General_100_BIN2 NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223140553_MakeRequestKeyCaseSensitive'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261223140553_MakeRequestKeyCaseSensitive', N'10.0.16');
END;

COMMIT;
GO
