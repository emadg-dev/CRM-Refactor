-- Development-only seed data for the Activity registration HTTP request file.
-- Run manually against the isolated Compose Crm database after migrations.
-- This script is idempotent and creates one Development Tenant and one Contact for it.
SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

DECLARE @LockResult int;
EXEC @LockResult = sys.sp_getapplock
    @Resource = N'CRM.DevSeed',
    @LockMode = 'Exclusive',
    @LockOwner = 'Transaction',
    @LockTimeout = 10000;

IF @LockResult < 0
    THROW 51100, 'Another development seed operation is already running.', 1;

DECLARE @TenantId INT;
DECLARE @ContactId BIGINT;

SELECT TOP (1) @TenantId = TenantId
FROM dbo.Tenants
WHERE Name = N'Development Tenant'
ORDER BY TenantId;

IF @TenantId IS NULL
BEGIN
    INSERT INTO dbo.Tenants (Name)
    VALUES (N'Development Tenant');

    SET @TenantId = CONVERT(INT, SCOPE_IDENTITY());
END;

SELECT TOP (1) @ContactId = Id
FROM dbo.cntContact
WHERE TenantId = @TenantId
ORDER BY Id;

IF @ContactId IS NULL
BEGIN
    SELECT @ContactId = ISNULL(MAX(Id), 0) + 1
    FROM dbo.cntContact WITH (UPDLOCK, HOLDLOCK);

    INSERT INTO dbo.cntContact (Id, TenantId, LastActivityAt)
    VALUES (@ContactId, @TenantId, NULL);
END;

COMMIT TRANSACTION;

SELECT @TenantId AS TenantId, @ContactId AS ContactId;