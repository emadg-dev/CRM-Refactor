BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223145926_AddTenantManagement'
)
BEGIN
    CREATE TABLE [Tenants] (
        [TenantId] int NOT NULL IDENTITY,
        [Name] nvarchar(200) NOT NULL,
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_Tenants] PRIMARY KEY ([TenantId])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223145926_AddTenantManagement'
)
BEGIN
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
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223145926_AddTenantManagement'
)
BEGIN
    CREATE INDEX [IX_cntContact_TenantId] ON [cntContact] ([TenantId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223145926_AddTenantManagement'
)
BEGIN
    ALTER TABLE [cntContact] ADD CONSTRAINT [FK_cntContact_Tenants_TenantId] FOREIGN KEY ([TenantId]) REFERENCES [Tenants] ([TenantId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223145926_AddTenantManagement'
)
BEGIN
    ALTER TABLE [crmActivity] ADD CONSTRAINT [FK_crmActivity_Tenants_TenantId] FOREIGN KEY ([TenantId]) REFERENCES [Tenants] ([TenantId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223145926_AddTenantManagement'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261223145926_AddTenantManagement', N'10.0.16');
END;

COMMIT;
GO
