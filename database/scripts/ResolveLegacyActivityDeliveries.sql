/*
    Explicit, operator-reviewed resolution of LegacyUnknown deliveries.

    Populate @Reviewed with exact ActivityId / Channel / Action / Reason values.
    Allowed actions:
      MarkDone: independently verified delivery; no message is sent.
      Resend: explicitly authorize a fresh ActivityCreated.v1 event for the selected channel.

    This script intentionally has no automatic selection query.
    Do not run legacy and new delivery dispatchers concurrently; they do not share a delivery lease.
*/
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Reviewed TABLE
(
    ActivityId bigint NOT NULL,
    Channel int NOT NULL,
    Action varchar(10) NOT NULL,
    Reason nvarchar(500) NOT NULL,
    PRIMARY KEY (ActivityId, Channel)
);

/* Example only; replace with reviewed records before execution.
INSERT @Reviewed (ActivityId, Channel, Action, Reason)
VALUES
    (12345, 1, 'MarkDone', N'Confirmed in the legacy notification audit log.'),
    (12346, 2, 'Resend', N'Customer confirmed no webhook was received; approved by change CHG-123.');
*/

IF NOT EXISTS (SELECT 1 FROM @Reviewed)
    THROW 51100, 'No reviewed records were supplied. No changes were made.', 1;

IF EXISTS
(
    SELECT 1 FROM @Reviewed
    WHERE Channel NOT IN (1, 2)
       OR Action NOT IN ('MarkDone', 'Resend')
       OR LEN(LTRIM(RTRIM(Reason))) < 15
)
    THROW 51101, 'Each record requires a valid channel, action and review reason of at least 15 characters.', 1;

IF OBJECT_ID(N'dbo.ActivityDeliveryReplayAudit', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ActivityDeliveryReplayAudit
    (
        ReplayAuditId bigint IDENTITY(1,1) NOT NULL
            CONSTRAINT PK_ActivityDeliveryReplayAudit PRIMARY KEY,
        ActivityId bigint NOT NULL,
        Channel int NOT NULL,
        Action varchar(10) NOT NULL,
        PreviousStatus int NOT NULL,
        NewEventId uniqueidentifier NULL,
        PreviousEventId uniqueidentifier NULL,
        Reason nvarchar(500) NOT NULL,
        ExecutedBy sysname NOT NULL,
        ExecutedAt datetime2(7) NOT NULL CONSTRAINT DF_ActivityDeliveryReplayAudit_ExecutedAt DEFAULT (SYSUTCDATETIME())
    );
END;

IF EXISTS
(
    SELECT 1
    FROM @Reviewed AS r
    LEFT JOIN dbo.ActivityDelivery AS d
        ON d.ActivityId = r.ActivityId AND d.Channel = r.Channel
    WHERE d.ActivityId IS NULL OR d.Status <> 3
)
    THROW 51102, 'Every selected delivery must exist and currently be LegacyUnknown. No changes were made.', 1;

IF EXISTS
(
    SELECT 1
    FROM @Reviewed AS r
    JOIN dbo.ActivityDelivery AS d
        ON d.ActivityId = r.ActivityId AND d.Channel = r.Channel
    WHERE d.LeaseToken IS NOT NULL OR d.LeaseUntil > SYSUTCDATETIME()
)
    THROW 51103, 'A selected delivery has an active lease. No changes were made.', 1;

IF EXISTS
(
    SELECT 1
    FROM @Reviewed AS r
    JOIN dbo.ActivityDelivery AS otherChannel
        ON otherChannel.ActivityId = r.ActivityId
       AND otherChannel.Channel <> r.Channel
    WHERE r.Action = 'Resend'
      AND otherChannel.Status = 0
)
    THROW 51105, 'Resend is blocked while the other channel is Pending; resolve it first to avoid an unintended cross-channel delivery.', 1;

IF EXISTS
(
    SELECT 1
    FROM @Reviewed AS r
    JOIN dbo.ActivityDelivery AS d
        ON d.ActivityId = r.ActivityId AND d.Channel = r.Channel
    WHERE r.Action = 'Resend'
      AND r.Channel = 2
      AND NOT EXISTS
      (
          SELECT 1
          FROM dbo.TenantWebhookEndpoint AS endpoint
          JOIN dbo.crmActivity AS activity ON activity.TenantId = endpoint.TenantId
          WHERE activity.Id = r.ActivityId AND endpoint.IsEnabled = 1
      )
)
    THROW 51104, 'Webhook resend requires an enabled Tenant Webhook endpoint. No changes were made.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    CREATE TABLE #ReplayEvents
    (
        ActivityId bigint NOT NULL PRIMARY KEY,
        NewEventId uniqueidentifier NOT NULL,
        PreviousEventId uniqueidentifier NULL,
        Payload nvarchar(max) NOT NULL
    );

    ;WITH ReplayActivities AS
    (
        SELECT DISTINCT r.ActivityId
        FROM @Reviewed AS r
        WHERE r.Action = 'Resend'
    ),
    NewEvents AS
    (
        SELECT
            a.Id AS ActivityId,
            NEWID() AS NewEventId,
            a.TenantId,
            a.ContactId,
            a.Title,
            TODATETIMEOFFSET(a.CreatedAt, '+00:00') AS CreatedAt
        FROM ReplayActivities AS selected
        JOIN dbo.crmActivity AS a ON a.Id = selected.ActivityId
    )
    INSERT #ReplayEvents (ActivityId, NewEventId, PreviousEventId, Payload)
    SELECT
        e.ActivityId,
        e.NewEventId,
        existing.EventId,
        (
            SELECT
                e.NewEventId AS EventId,
                e.ActivityId AS ActivityId,
                e.TenantId AS TenantId,
                e.ContactId AS ContactId,
                e.Title AS Title,
                e.CreatedAt AS CreatedAt
            FOR JSON PATH, WITHOUT_ARRAY_WRAPPER
        )
    FROM NewEvents AS e
    OUTER APPLY
    (
        SELECT TOP (1) message.EventId
        FROM dbo.OutboxMessage AS message
        WHERE message.ActivityId = e.ActivityId
          AND message.EventType = N'ActivityCreated.v1'
    ) AS existing;

    UPDATE message
    SET EventId = replay.NewEventId,
        Payload = replay.Payload,
        CreatedAt = SYSUTCDATETIME(),
        PublishedAt = NULL,
        LeaseUntil = NULL,
        LeaseToken = NULL,
        AttemptCount = 0,
        LastError = NULL
    FROM dbo.OutboxMessage AS message
    JOIN #ReplayEvents AS replay ON replay.ActivityId = message.ActivityId
    WHERE message.EventType = N'ActivityCreated.v1';

    INSERT dbo.OutboxMessage
    (
        EventId, ActivityId, EventType, Payload, CreatedAt,
        PublishedAt, LeaseUntil, LeaseToken, AttemptCount, LastError
    )
    SELECT
        replay.NewEventId,
        replay.ActivityId,
        N'ActivityCreated.v1',
        replay.Payload,
        SYSUTCDATETIME(),
        NULL, NULL, NULL, 0, NULL
    FROM #ReplayEvents AS replay
    WHERE NOT EXISTS
    (
        SELECT 1 FROM dbo.OutboxMessage AS message
        WHERE message.ActivityId = replay.ActivityId
          AND message.EventType = N'ActivityCreated.v1'
    );

    UPDATE delivery
    SET Status = CASE WHEN reviewed.Action = 'MarkDone' THEN 1 ELSE 0 END,
        AttemptCount = CASE WHEN reviewed.Action = 'MarkDone' THEN delivery.AttemptCount ELSE 0 END,
        LastAttemptAt = CASE WHEN reviewed.Action = 'MarkDone' THEN delivery.LastAttemptAt ELSE NULL END,
        NextAttemptAt = CASE WHEN reviewed.Action = 'MarkDone' THEN NULL ELSE SYSUTCDATETIME() END,
        CompletedAt = CASE WHEN reviewed.Action = 'MarkDone' THEN SYSUTCDATETIME() ELSE NULL END,
        LastError = NULL,
        LeaseUntil = NULL,
        LeaseToken = NULL
    FROM dbo.ActivityDelivery AS delivery
    JOIN @Reviewed AS reviewed
      ON reviewed.ActivityId = delivery.ActivityId
     AND reviewed.Channel = delivery.Channel;

    INSERT dbo.ActivityDeliveryReplayAudit
    (
        ActivityId, Channel, Action, PreviousStatus,
        NewEventId, PreviousEventId, Reason, ExecutedBy
    )
    SELECT
        reviewed.ActivityId,
        reviewed.Channel,
        reviewed.Action,
        3,
        replay.NewEventId,
        replay.PreviousEventId,
        reviewed.Reason,
        SUSER_SNAME()
    FROM @Reviewed AS reviewed
    LEFT JOIN #ReplayEvents AS replay ON replay.ActivityId = reviewed.ActivityId;

    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

SELECT *
FROM dbo.ActivityDeliveryReplayAudit
WHERE ExecutedAt >= DATEADD(MINUTE, -5, SYSUTCDATETIME())
ORDER BY ReplayAuditId DESC;
