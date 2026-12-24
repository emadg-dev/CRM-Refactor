/*
    Legacy ActivityDelivery backfill.
    Dry-run is the default. Reuse @RunId to resume an interrupted run.
    Use a NEW @RunId for final reconciliation after legacy delivery dispatchers are stopped.
    Do not run legacy and new delivery dispatchers concurrently; they do not share a delivery lease.
    Existing Delivery rows are never overwritten or downgraded.
*/
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @ApplyChanges bit = 0;
DECLARE @BatchSize int = 500;
DECLARE @RunId uniqueidentifier = 'B7D9D9F0-75C4-4B12-A7CF-7EDE9F41D811';

IF @BatchSize NOT BETWEEN 1 AND 5000
    THROW 51000, 'BatchSize must be between 1 and 5000.', 1;
IF OBJECT_ID(N'dbo.crmActivity', N'U') IS NULL
    THROW 51001, 'dbo.crmActivity does not exist.', 1;
IF OBJECT_ID(N'dbo.ActivityDelivery', N'U') IS NULL
    THROW 51002, 'dbo.ActivityDelivery does not exist. Apply schema migrations first.', 1;
IF COL_LENGTH(N'dbo.crmActivity', N'NotificationCreated') IS NULL
   OR COL_LENGTH(N'dbo.crmActivity', N'WebhookSent') IS NULL
    THROW 51003, 'Expected legacy flags NotificationCreated and WebhookSent are missing.', 1;

IF @ApplyChanges = 0
BEGIN
    SELECT v.Channel, v.TargetStatus, COUNT_BIG(*) AS MissingDeliveryCount
    FROM dbo.crmActivity AS a
    CROSS APPLY
    (
        VALUES
            (1, CASE WHEN a.NotificationCreated = 1 THEN 1 ELSE 3 END),
            (2, CASE WHEN a.WebhookSent = 1 THEN 1 ELSE 3 END)
    ) AS v(Channel, TargetStatus)
    WHERE NOT EXISTS
    (
        SELECT 1 FROM dbo.ActivityDelivery AS d
        WHERE d.ActivityId = a.Id AND d.Channel = v.Channel
    )
    GROUP BY v.Channel, v.TargetStatus
    ORDER BY v.Channel, v.TargetStatus;

    SELECT
        COUNT_BIG(*) AS ActivityCount,
        SUM(CASE WHEN d1.ActivityId IS NULL THEN 1 ELSE 0 END) AS MissingNotificationDeliveries,
        SUM(CASE WHEN d2.ActivityId IS NULL THEN 1 ELSE 0 END) AS MissingWebhookDeliveries
    FROM dbo.crmActivity AS a
    LEFT JOIN dbo.ActivityDelivery AS d1 ON d1.ActivityId = a.Id AND d1.Channel = 1
    LEFT JOIN dbo.ActivityDelivery AS d2 ON d2.ActivityId = a.Id AND d2.Channel = 2;

    PRINT 'DRY RUN ONLY. No rows were changed. Set @ApplyChanges = 1 to execute.';
    RETURN;
END;

IF OBJECT_ID(N'dbo.ActivityDeliveryBackfillCheckpoint', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ActivityDeliveryBackfillCheckpoint
    (
        RunId uniqueidentifier NOT NULL CONSTRAINT PK_ActivityDeliveryBackfillCheckpoint PRIMARY KEY,
        LastActivityId bigint NOT NULL CONSTRAINT DF_ActivityDeliveryBackfillCheckpoint_LastActivityId DEFAULT (0),
        ProcessedActivityCount bigint NOT NULL CONSTRAINT DF_ActivityDeliveryBackfillCheckpoint_Processed DEFAULT (0),
        StartedAt datetime2(7) NOT NULL CONSTRAINT DF_ActivityDeliveryBackfillCheckpoint_StartedAt DEFAULT (SYSUTCDATETIME()),
        UpdatedAt datetime2(7) NOT NULL CONSTRAINT DF_ActivityDeliveryBackfillCheckpoint_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        CompletedAt datetime2(7) NULL
    );
END;

DECLARE @LockResult int;
DECLARE @LockResource nvarchar(255) = CONCAT(N'CRM.ActivityDeliveryBackfill.', CONVERT(nvarchar(36), @RunId));
EXEC @LockResult = sys.sp_getapplock
    @Resource = @LockResource,
    @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0;
IF @LockResult < 0
    THROW 51004, 'Another process is already executing this Backfill RunId.', 1;

IF NOT EXISTS (SELECT 1 FROM dbo.ActivityDeliveryBackfillCheckpoint WHERE RunId = @RunId)
    INSERT dbo.ActivityDeliveryBackfillCheckpoint (RunId, LastActivityId) VALUES (@RunId, 0);

DECLARE @LastActivityId bigint;
DECLARE @NextActivityId bigint;
DECLARE @BatchCount int;

SELECT @LastActivityId = LastActivityId
FROM dbo.ActivityDeliveryBackfillCheckpoint WHERE RunId = @RunId;

IF EXISTS (SELECT 1 FROM dbo.ActivityDeliveryBackfillCheckpoint WHERE RunId = @RunId AND CompletedAt IS NOT NULL)
    PRINT 'This RunId is already complete. Use a new RunId for final reconciliation.';
ELSE
BEGIN
    CREATE TABLE #ActivityBatch
    (
        Id bigint NOT NULL PRIMARY KEY,
        NotificationCreated bit NOT NULL,
        WebhookSent bit NOT NULL
    );

    WHILE 1 = 1
    BEGIN
        BEGIN TRY
            BEGIN TRANSACTION;
            TRUNCATE TABLE #ActivityBatch;

            INSERT #ActivityBatch (Id, NotificationCreated, WebhookSent)
            SELECT TOP (@BatchSize) a.Id, a.NotificationCreated, a.WebhookSent
            FROM dbo.crmActivity AS a WITH (UPDLOCK, ROWLOCK)
            WHERE a.Id > @LastActivityId
            ORDER BY a.Id;

            SELECT @BatchCount = COUNT(*), @NextActivityId = MAX(Id) FROM #ActivityBatch;

            IF @BatchCount = 0
            BEGIN
                UPDATE dbo.ActivityDeliveryBackfillCheckpoint
                SET CompletedAt = SYSUTCDATETIME(), UpdatedAt = SYSUTCDATETIME()
                WHERE RunId = @RunId;
                COMMIT TRANSACTION;
                BREAK;
            END;

            INSERT dbo.ActivityDelivery (ActivityId, Channel, Status, AttemptCount, CreatedAt)
            SELECT b.Id, 1, CASE WHEN b.NotificationCreated = 1 THEN 1 ELSE 3 END, 0, SYSUTCDATETIME()
            FROM #ActivityBatch AS b
            WHERE NOT EXISTS
            (
                SELECT 1 FROM dbo.ActivityDelivery AS d WITH (UPDLOCK, HOLDLOCK)
                WHERE d.ActivityId = b.Id AND d.Channel = 1
            );

            INSERT dbo.ActivityDelivery (ActivityId, Channel, Status, AttemptCount, CreatedAt)
            SELECT b.Id, 2, CASE WHEN b.WebhookSent = 1 THEN 1 ELSE 3 END, 0, SYSUTCDATETIME()
            FROM #ActivityBatch AS b
            WHERE NOT EXISTS
            (
                SELECT 1 FROM dbo.ActivityDelivery AS d WITH (UPDLOCK, HOLDLOCK)
                WHERE d.ActivityId = b.Id AND d.Channel = 2
            );

            UPDATE dbo.ActivityDeliveryBackfillCheckpoint
            SET LastActivityId = @NextActivityId,
                ProcessedActivityCount = ProcessedActivityCount + @BatchCount,
                UpdatedAt = SYSUTCDATETIME()
            WHERE RunId = @RunId;

            COMMIT TRANSACTION;
            SET @LastActivityId = @NextActivityId;
        END TRY
        BEGIN CATCH
            IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
            THROW;
        END CATCH;
    END;
END;

EXEC sys.sp_releaseapplock
    @Resource = @LockResource,
    @LockOwner = 'Session';

SELECT * FROM dbo.ActivityDeliveryBackfillCheckpoint WHERE RunId = @RunId;
SELECT Channel, Status, COUNT_BIG(*) AS DeliveryCount
FROM dbo.ActivityDelivery GROUP BY Channel, Status ORDER BY Channel, Status;
