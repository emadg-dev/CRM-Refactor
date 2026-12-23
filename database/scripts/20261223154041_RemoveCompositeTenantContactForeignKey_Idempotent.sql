BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223154041_RemoveCompositeTenantContactForeignKey'
)
BEGIN
    ALTER TABLE [crmActivity] DROP CONSTRAINT [FK_crmActivity_cntContact_ContactId_TenantId];
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223154041_RemoveCompositeTenantContactForeignKey'
)
BEGIN
    DROP INDEX [IX_crmActivity_ContactId_TenantId] ON [crmActivity];
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223154041_RemoveCompositeTenantContactForeignKey'
)
BEGIN
    ALTER TABLE [cntContact] DROP CONSTRAINT [AK_cntContact_Id_TenantId];
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223154041_RemoveCompositeTenantContactForeignKey'
)
BEGIN
    CREATE INDEX [IX_crmActivity_ContactId] ON [crmActivity] ([ContactId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223154041_RemoveCompositeTenantContactForeignKey'
)
BEGIN
    ALTER TABLE [crmActivity] ADD CONSTRAINT [FK_crmActivity_cntContact_ContactId] FOREIGN KEY ([ContactId]) REFERENCES [cntContact] ([Id]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223154041_RemoveCompositeTenantContactForeignKey'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261223154041_RemoveCompositeTenantContactForeignKey', N'10.0.16');
END;

COMMIT;
GO
