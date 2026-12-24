BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224122111_AddTenantWebhookEndpointAndDeliveryLeases'
)
BEGIN
    ALTER TABLE [ActivityDelivery] ADD [LeaseToken] uniqueidentifier NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224122111_AddTenantWebhookEndpointAndDeliveryLeases'
)
BEGIN
    ALTER TABLE [ActivityDelivery] ADD [LeaseUntil] datetime2 NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224122111_AddTenantWebhookEndpointAndDeliveryLeases'
)
BEGIN
    CREATE TABLE [TenantWebhookEndpoint] (
        [TenantId] int NOT NULL,
        [Url] nvarchar(2048) NOT NULL,
        [IsEnabled] bit NOT NULL,
        [AuthenticationType] int NOT NULL DEFAULT 0,
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UpdatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_TenantWebhookEndpoint] PRIMARY KEY ([TenantId]),
        CONSTRAINT [FK_TenantWebhookEndpoint_Tenants_TenantId] FOREIGN KEY ([TenantId]) REFERENCES [Tenants] ([TenantId]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224122111_AddTenantWebhookEndpointAndDeliveryLeases'
)
BEGIN
    EXEC(N'CREATE INDEX [IX_ActivityDelivery_DueRetries] ON [ActivityDelivery] ([Channel], [Status], [NextAttemptAt]) WHERE [Channel] = 2 AND [Status] = 0');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261224122111_AddTenantWebhookEndpointAndDeliveryLeases'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261224122111_AddTenantWebhookEndpointAndDeliveryLeases', N'10.0.16');
END;

COMMIT;
GO
