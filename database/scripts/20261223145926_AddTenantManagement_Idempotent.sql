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
        FROM
        (
            SELECT TenantId FROM dbo.cntContact
            UNION
            SELECT TenantId FROM dbo.crmActivity
        ) AS legacyTenants
        WHERE TenantId <= 0
    )
    BEGIN
        THROW 51001,
            'Tenant migration blocked: legacy rows contain a non-positive TenantId. Correct those rows before retrying.',
            1;
    END;

    SET IDENTITY_INSERT dbo.Tenants ON;

    BEGIN TRY
        INSERT INTO dbo.Tenants (TenantId, Name, IsActive)
        SELECT
            legacyTenants.TenantId,
            CASE
                WHEN legacyTenants.TenantId = 1 THEN N'Legacy Organization'
                ELSE CONCAT(N'Legacy Tenant ', legacyTenants.TenantId)
            END,
            1
        FROM
        (
            SELECT TenantId FROM dbo.cntContact
            UNION
            SELECT TenantId FROM dbo.crmActivity
        ) AS legacyTenants
        WHERE NOT EXISTS
        (
            SELECT 1
            FROM dbo.Tenants AS tenant
            WHERE tenant.TenantId = legacyTenants.TenantId
        );
    END TRY
    BEGIN CATCH
        SET IDENTITY_INSERT dbo.Tenants OFF;
        THROW;
    END CATCH;

    SET IDENTITY_INSERT dbo.Tenants OFF;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223145926_AddTenantManagement'
)
BEGIN
    ALTER TABLE [dbo].[cntContact] WITH NOCHECK
        ADD CONSTRAINT [FK_cntContact_Tenants_TenantId]
        FOREIGN KEY ([TenantId]) REFERENCES [dbo].[Tenants] ([TenantId]);

    ALTER TABLE [dbo].[crmActivity] WITH NOCHECK
        ADD CONSTRAINT [FK_crmActivity_Tenants_TenantId]
        FOREIGN KEY ([TenantId]) REFERENCES [dbo].[Tenants] ([TenantId]);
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
