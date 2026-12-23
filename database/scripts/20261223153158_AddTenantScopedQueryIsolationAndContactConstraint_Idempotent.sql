BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223153158_AddTenantScopedQueryIsolationAndContactConstraint'
)
BEGIN
    ALTER TABLE [cntContact] ADD CONSTRAINT [AK_cntContact_Id_TenantId] UNIQUE ([Id], [TenantId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223153158_AddTenantScopedQueryIsolationAndContactConstraint'
)
BEGIN
    CREATE INDEX [IX_crmActivity_ContactId_TenantId] ON [crmActivity] ([ContactId], [TenantId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223153158_AddTenantScopedQueryIsolationAndContactConstraint'
)
BEGIN
    IF EXISTS
    (
        SELECT 1
        FROM dbo.crmActivity AS activity
        LEFT JOIN dbo.cntContact AS contact
            ON contact.Id = activity.ContactId
           AND contact.TenantId = activity.TenantId
        WHERE contact.Id IS NULL
    )
    BEGIN
        THROW 51002,
            'Tenant isolation migration blocked: one or more Activities reference a missing Contact or a Contact from another Tenant.',
            1;
    END;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223153158_AddTenantScopedQueryIsolationAndContactConstraint'
)
BEGIN
    ALTER TABLE [crmActivity] ADD CONSTRAINT [FK_crmActivity_cntContact_ContactId_TenantId] FOREIGN KEY ([ContactId], [TenantId]) REFERENCES [cntContact] ([Id], [TenantId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223153158_AddTenantScopedQueryIsolationAndContactConstraint'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261223153158_AddTenantScopedQueryIsolationAndContactConstraint', N'10.0.16');
END;

COMMIT;
GO
