using CRM.Api.Features.Activities;
using CRM.Core.Entities;
using CRM.Infrastructure;
using CRM.Infrastructure.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CRM.Tests;

public sealed class ActivityRegistrationSqlServerTests
{
    [SqlServerFact]
    public async Task RegisterAsync_IsIdempotentAndDoesNotMoveContactActivityTimeBackwards()
    {
        var options = CreateOptions();
        var (tenantId, contactId) = await CreateTenantAndContactAsync(options, DateTime.UtcNow.AddDays(2));

        try
        {
            var tenantContext = new MutableTenantContext(tenantId);
            await using var db = new CrmDbContext(options, tenantContext);
            var service = new ActivityRegistrationService(db, tenantContext);

            var created = await service.RegisterAsync(contactId, "Meeting", "request-key-1", CancellationToken.None);
            var duplicate = await service.RegisterAsync(contactId, "Meeting", "request-key-1", CancellationToken.None);
            var conflict = await service.RegisterAsync(contactId, "Call", "request-key-1", CancellationToken.None);

            Assert.Equal(ActivityRegistrationStatus.Created, created.Status);
            Assert.Equal(ActivityRegistrationStatus.Duplicate, duplicate.Status);
            Assert.Equal(ActivityRegistrationStatus.Conflict, conflict.Status);
            Assert.Equal(created.Response!.ActivityId, duplicate.Response!.ActivityId);
            Assert.Equal(created.Response.ActivityId, conflict.Response!.ActivityId);

            Assert.Equal(1, await db.Activities.CountAsync());
            Assert.Equal(2, await db.ActivityDeliveries.CountAsync());
            Assert.Equal(1, await db.OutboxMessages.CountAsync());

            var contact = await db.Contacts.AsNoTracking().SingleAsync(x => x.Id == contactId);
            Assert.True(contact.LastActivityAt >= DateTime.UtcNow.AddDays(1));
        }
        finally
        {
            await CleanupTenantAsync(options, tenantId);
        }
    }

    [SqlServerFact]
    public async Task RegisterAsync_ScopesRequestKeyByTenantAndPreservesCaseSensitivity()
    {
        var options = CreateOptions();
        var first = await CreateTenantAndContactAsync(options);
        var second = await CreateTenantAndContactAsync(options);

        try
        {
            var firstContext = new MutableTenantContext(first.TenantId);
            await using var firstDb = new CrmDbContext(options, firstContext);
            var firstService = new ActivityRegistrationService(firstDb, firstContext);

            var secondContext = new MutableTenantContext(second.TenantId);
            await using var secondDb = new CrmDbContext(options, secondContext);
            var secondService = new ActivityRegistrationService(secondDb, secondContext);

            var firstResult = await firstService.RegisterAsync(first.ContactId, "Meeting", "Shared-Key", CancellationToken.None);
            var secondTenantResult = await secondService.RegisterAsync(second.ContactId, "Meeting", "Shared-Key", CancellationToken.None);
            var caseVariant = await firstService.RegisterAsync(first.ContactId, "Meeting", "shared-key", CancellationToken.None);

            Assert.Equal(ActivityRegistrationStatus.Created, firstResult.Status);
            Assert.Equal(ActivityRegistrationStatus.Created, secondTenantResult.Status);
            Assert.Equal(ActivityRegistrationStatus.Created, caseVariant.Status);
            Assert.NotEqual(firstResult.Response!.ActivityId, secondTenantResult.Response!.ActivityId);
            Assert.NotEqual(firstResult.Response.ActivityId, caseVariant.Response!.ActivityId);
        }
        finally
        {
            await CleanupTenantAsync(options, first.TenantId);
            await CleanupTenantAsync(options, second.TenantId);
        }
    }

    [SqlServerFact]
    public async Task RegisterAsync_RollsBackActivityContactDeliveryAndOutboxWhenOutboxInsertFails()
    {
        var options = CreateOptions();
        var originalLastActivityAt = DateTime.UtcNow.AddDays(-3);
        var (tenantId, contactId) = await CreateTenantAndContactAsync(options, originalLastActivityAt);
        const string constraintName = "CK_Test_RejectActivityOutboxInsert";

        try
        {
            await using (var setup = new CrmDbContext(options))
            {
                await setup.Database.ExecuteSqlRawAsync($"""
                    ALTER TABLE dbo.OutboxMessage WITH NOCHECK
                    ADD CONSTRAINT {constraintName} CHECK (1 = 0);
                    """);
            }

            var tenantContext = new MutableTenantContext(tenantId);
            await using (var db = new CrmDbContext(options, tenantContext))
            {
                var service = new ActivityRegistrationService(db, tenantContext);

                var exception = await Assert.ThrowsAsync<DbUpdateException>(() =>
                    service.RegisterAsync(
                        contactId,
                        "Rollback verification",
                        "rollback-request-key",
                        CancellationToken.None));

                Assert.IsType<SqlException>(exception.GetBaseException());
                Assert.Equal(547, ((SqlException)exception.GetBaseException()).Number);
            }

            await using (var verify = new CrmDbContext(options, new MutableTenantContext(tenantId)))
            {
                Assert.Empty(await verify.Activities.AsNoTracking().ToListAsync());
                Assert.Empty(await verify.ActivityDeliveries.AsNoTracking().ToListAsync());
                Assert.Empty(await verify.OutboxMessages.AsNoTracking().ToListAsync());

                var contact = await verify.Contacts.AsNoTracking().SingleAsync(x => x.Id == contactId);
                Assert.Equal(originalLastActivityAt, contact.LastActivityAt);
            }
        }
        finally
        {
            await using (var cleanup = new CrmDbContext(options))
            {
                await cleanup.Database.ExecuteSqlRawAsync(
                    $"IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'{constraintName}') ALTER TABLE dbo.OutboxMessage DROP CONSTRAINT {constraintName};");
            }

            await CleanupTenantAsync(options, tenantId);
        }
    }

    [SqlServerFact]
    public async Task RegisterAsync_HandlesTwentyConcurrentRequestsWithOneActivity()
    {
        var options = CreateOptions();
        var (tenantId, contactId) = await CreateTenantAndContactAsync(options);

        try
        {
            var tasks = Enumerable.Range(0, 20).Select(async _ =>
            {
                var tenantContext = new MutableTenantContext(tenantId);
                await using var db = new CrmDbContext(options, tenantContext);
                var service = new ActivityRegistrationService(db, tenantContext);
                return await service.RegisterAsync(
                    contactId, "Concurrent Meeting", "concurrent-request-key", CancellationToken.None);
            });

            var results = await Task.WhenAll(tasks);
            Assert.Equal(20, results.Length);
            Assert.Single(results, x => x.Status == ActivityRegistrationStatus.Created);
            Assert.Equal(19, results.Count(x => x.Status == ActivityRegistrationStatus.Duplicate));
            Assert.DoesNotContain(results, x => x.Status == ActivityRegistrationStatus.Conflict);

            var activityIds = results.Select(x => x.Response!.ActivityId).Distinct().ToArray();
            Assert.Single(activityIds);

            await using var verify = new CrmDbContext(options, new MutableTenantContext(tenantId));
            Assert.Equal(1, await verify.Activities.CountAsync());
            Assert.Equal(2, await verify.ActivityDeliveries.CountAsync());
            Assert.Equal(1, await verify.OutboxMessages.CountAsync());
        }
        finally
        {
            await CleanupTenantAsync(options, tenantId);
        }
    }

    private static DbContextOptions<CrmDbContext> CreateOptions()
    {
        var connectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("CRM_TEST_CONNECTION_STRING is required for SQL Server integration tests.");

        return new DbContextOptionsBuilder<CrmDbContext>()
            .UseSqlServer(connectionString)
            .Options;
    }

    private static async Task<(int TenantId, long ContactId)> CreateTenantAndContactAsync(
        DbContextOptions<CrmDbContext> options, DateTime? lastActivityAt = null)
    {
        await using var db = new CrmDbContext(options);
        var tenant = new Tenant { Name = "Activity registration test tenant", CreatedAt = DateTime.UtcNow };
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();

        var contactId = DateTime.UtcNow.Ticks + Random.Shared.Next(1, 1000);
        db.Contacts.Add(new CntContact
        {
            Id = contactId,
            TenantId = tenant.TenantId,
            LastActivityAt = lastActivityAt
        });
        await db.SaveChangesAsync();

        return (tenant.TenantId, contactId);
    }

    private static async Task CleanupTenantAsync(DbContextOptions<CrmDbContext> options, int tenantId)
    {
        await using var db = new CrmDbContext(options);
        var activityIds = await db.Activities.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId)
            .Select(x => x.Id)
            .ToArrayAsync();

        if (activityIds.Length > 0)
        {
            await db.Notifications.IgnoreQueryFilters()
                .Where(x => activityIds.Contains(x.ActivityId)).ExecuteDeleteAsync();
            await db.OutboxMessages.IgnoreQueryFilters()
                .Where(x => activityIds.Contains(x.ActivityId)).ExecuteDeleteAsync();
            await db.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => activityIds.Contains(x.ActivityId)).ExecuteDeleteAsync();
            await db.Activities.IgnoreQueryFilters()
                .Where(x => activityIds.Contains(x.Id)).ExecuteDeleteAsync();
        }

        await db.TenantWebhookEndpoints.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId).ExecuteDeleteAsync();
        await db.Contacts.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId).ExecuteDeleteAsync();
        await db.Tenants.Where(x => x.TenantId == tenantId).ExecuteDeleteAsync();
    }

    private sealed class MutableTenantContext(int tenantId) : ITenantContext
    {
        public int? TenantId { get; } = tenantId;
    }
}
