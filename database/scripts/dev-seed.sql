-- Development-only seed data for the Activity registration HTTP request file.
-- Run manually against the isolated Compose Crm database after migrations.
SET NOCOUNT ON;

DECLARE @TenantId INT;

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

IF NOT EXISTS (SELECT 1 FROM dbo.cntContact WHERE Id = 1)
BEGIN
    INSERT INTO dbo.cntContact (Id, TenantId, LastActivityAt)
    VALUES (1, @TenantId, NULL);
END;