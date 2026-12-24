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
