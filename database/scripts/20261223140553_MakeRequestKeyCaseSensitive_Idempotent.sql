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
