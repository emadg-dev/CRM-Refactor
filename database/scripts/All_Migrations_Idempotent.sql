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
