IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261222172147_Baseline'
)
BEGIN
    IF OBJECT_ID(N'dbo.cntContact', N'U') IS NULL
    BEGIN
        CREATE TABLE [dbo].[cntContact]
        (
            [Id] BIGINT NOT NULL,
            [TenantId] INT NOT NULL,
            [LastActivityAt] DATETIME2 NULL,
            CONSTRAINT [PK_cntContact] PRIMARY KEY ([Id])
        );
    END;

    IF OBJECT_ID(N'dbo.crmActivity', N'U') IS NULL
    BEGIN
        CREATE TABLE [dbo].[crmActivity]
        (
            [Id] BIGINT IDENTITY(1,1) NOT NULL,
            [TenantId] INT NOT NULL,
            [ContactId] BIGINT NOT NULL,
            [Title] NVARCHAR(200) NOT NULL,
            [CreatedAt] DATETIME2 NOT NULL
                CONSTRAINT [DF_crmActivity_CreatedAt] DEFAULT (SYSUTCDATETIME()),
            [WebhookSent] BIT NOT NULL,
            [NotificationCreated] BIT NOT NULL,
            CONSTRAINT [PK_crmActivity] PRIMARY KEY ([Id])
        );
    END;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261222172147_Baseline'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261222172147_Baseline', N'10.0.16');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223115634_ExpandActivityDeliveryOutbox'
)
BEGIN
    ALTER TABLE [crmActivity] ADD [RequestHash] char(64) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223115634_ExpandActivityDeliveryOutbox'
)
BEGIN
    ALTER TABLE [crmActivity] ADD [RequestKey] nvarchar(200) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223115634_ExpandActivityDeliveryOutbox'
)
BEGIN
    CREATE TABLE [ActivityDelivery] (
        [ActivityId] bigint NOT NULL,
        [Channel] int NOT NULL,
        [Status] int NOT NULL DEFAULT 0,
        [AttemptCount] int NOT NULL DEFAULT 0,
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [LastAttemptAt] datetime2 NULL,
        [NextAttemptAt] datetime2 NULL,
        [CompletedAt] datetime2 NULL,
        [LastError] nvarchar(2000) NULL,
        CONSTRAINT [PK_ActivityDelivery] PRIMARY KEY ([ActivityId], [Channel]),
        CONSTRAINT [FK_ActivityDelivery_crmActivity_ActivityId] FOREIGN KEY ([ActivityId]) REFERENCES [crmActivity] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223115634_ExpandActivityDeliveryOutbox'
)
BEGIN
    CREATE TABLE [Notification] (
        [Id] bigint NOT NULL IDENTITY,
        [ActivityId] bigint NOT NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_Notification] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_Notification_crmActivity_ActivityId] FOREIGN KEY ([ActivityId]) REFERENCES [crmActivity] ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223115634_ExpandActivityDeliveryOutbox'
)
BEGIN
    CREATE TABLE [OutboxMessage] (
        [Id] bigint NOT NULL IDENTITY,
        [EventId] uniqueidentifier NOT NULL DEFAULT (NEWSEQUENTIALID()),
        [ActivityId] bigint NOT NULL,
        [EventType] nvarchar(200) NOT NULL,
        [Payload] nvarchar(max) NOT NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [PublishedAt] datetime2 NULL,
        [LeaseUntil] datetime2 NULL,
        [LeaseToken] uniqueidentifier NULL,
        [AttemptCount] int NOT NULL DEFAULT 0,
        [LastError] nvarchar(2000) NULL,
        CONSTRAINT [PK_OutboxMessage] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_OutboxMessage_crmActivity_ActivityId] FOREIGN KEY ([ActivityId]) REFERENCES [crmActivity] ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223115634_ExpandActivityDeliveryOutbox'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_crmActivity_TenantId_RequestKey] ON [crmActivity] ([TenantId], [RequestKey]) WHERE [RequestKey] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223115634_ExpandActivityDeliveryOutbox'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Notification_ActivityId] ON [Notification] ([ActivityId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223115634_ExpandActivityDeliveryOutbox'
)
BEGIN
    CREATE UNIQUE INDEX [IX_OutboxMessage_ActivityId_EventType] ON [OutboxMessage] ([ActivityId], [EventType]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223115634_ExpandActivityDeliveryOutbox'
)
BEGIN
    CREATE UNIQUE INDEX [IX_OutboxMessage_EventId] ON [OutboxMessage] ([EventId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223115634_ExpandActivityDeliveryOutbox'
)
BEGIN
    EXEC(N'CREATE INDEX [IX_OutboxMessage_Pending] ON [OutboxMessage] ([CreatedAt]) WHERE [PublishedAt] IS NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223115634_ExpandActivityDeliveryOutbox'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261223115634_ExpandActivityDeliveryOutbox', N'10.0.16');
END;

COMMIT;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223140553_MakeRequestKeyCaseSensitive'
)
BEGIN
    DROP INDEX [UX_crmActivity_TenantId_RequestKey] ON [crmActivity];
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223140553_MakeRequestKeyCaseSensitive'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[crmActivity]') AND [c].[name] = N'RequestKey');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [crmActivity] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [crmActivity] ALTER COLUMN [RequestKey] nvarchar(200) COLLATE Latin1_General_100_BIN2 NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261223140553_MakeRequestKeyCaseSensitive'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_crmActivity_TenantId_RequestKey] ON [crmActivity] ([TenantId], [RequestKey]) WHERE [RequestKey] IS NOT NULL');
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
        ) AS existingTenants
        WHERE existingTenants.TenantId = 1
    )
    AND NOT EXISTS (SELECT 1 FROM dbo.Tenants WHERE TenantId = 1)
    BEGIN
        IF EXISTS
        (
            SELECT 1
            FROM
            (
                SELECT TenantId FROM dbo.cntContact
                UNION
                SELECT TenantId FROM dbo.crmActivity
            ) AS existingTenants
            WHERE existingTenants.TenantId <> 1
        )
        BEGIN
            THROW 51001,
                'Tenant migration blocked: legacy rows reference more than TenantId=1. Reconcile all legacy TenantIds explicitly before retrying.',
                1;
        END;

        SET IDENTITY_INSERT dbo.Tenants ON;

        INSERT INTO dbo.Tenants (TenantId, Name, IsActive)
        VALUES (1, N'Legacy Organization', 1);

        SET IDENTITY_INSERT dbo.Tenants OFF;
    END;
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

