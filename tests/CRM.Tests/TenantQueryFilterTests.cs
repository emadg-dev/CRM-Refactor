using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using CRM.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace CRM.Tests;

public sealed class TenantQueryFilterTests
{
    [Theory]
    [InlineData(1, 1, 101L)]
    [InlineData(2, 2, 202L)]
    public async Task TenantOwnedEntities_AreScopedAcrossAllQueryFilters(
        int tenantId, long expectedContactId, long expectedActivityId)
    {
        var options = new DbContextOptionsBuilder<CrmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;

        await using (var seed = new CrmDbContext(options))
        {
            seed.Tenants.AddRange(
                new Tenant { TenantId = 1, Name = "Tenant 1", CreatedAt = DateTime.UtcNow },
                new Tenant { TenantId = 2, Name = "Tenant 2", CreatedAt = DateTime.UtcNow });
            seed.Contacts.AddRange(
                new CntContact { Id = 1, TenantId = 1 },
                new CntContact { Id = 2, TenantId = 2 });
            seed.Activities.AddRange(
                new CrmActivity { Id = 101, TenantId = 1, ContactId = 1, Title = "Activity 1" },
                new CrmActivity { Id = 202, TenantId = 2, ContactId = 2, Title = "Activity 2" });
            seed.ActivityDeliveries.AddRange(
                new ActivityDelivery { ActivityId = 101, Channel = DeliveryChannel.Notification },
                new ActivityDelivery { ActivityId = 101, Channel = DeliveryChannel.Webhook },
                new ActivityDelivery { ActivityId = 202, Channel = DeliveryChannel.Notification },
                new ActivityDelivery { ActivityId = 202, Channel = DeliveryChannel.Webhook });
            seed.OutboxMessages.AddRange(
                new OutboxMessage { Id = 1001, EventId = Guid.NewGuid(), ActivityId = 101, EventType = "ActivityCreated", Payload = "{}" },
                new OutboxMessage { Id = 2002, EventId = Guid.NewGuid(), ActivityId = 202, EventType = "ActivityCreated", Payload = "{}" });
            seed.Notifications.AddRange(
                new Notification { Id = 3001, ActivityId = 101 },
                new Notification { Id = 4002, ActivityId = 202 });
            seed.TenantWebhookEndpoints.AddRange(
                new TenantWebhookEndpoint { TenantId = 1, Url = "https://tenant1.example/hooks" },
                new TenantWebhookEndpoint { TenantId = 2, Url = "https://tenant2.example/hooks" });
            await seed.SaveChangesAsync();
        }

        await using var db = new CrmDbContext(options, new TestTenantContext(tenantId));
        var contacts = await db.Contacts.Select(x => x.Id).ToListAsync();
        var activities = await db.Activities.Select(x => x.Id).ToListAsync();
        var deliveries = await db.ActivityDeliveries.Select(x => x.ActivityId).Distinct().ToListAsync();
        var outbox = await db.OutboxMessages.Select(x => x.ActivityId).ToListAsync();
        var notifications = await db.Notifications.Select(x => x.ActivityId).ToListAsync();
        var endpoints = await db.TenantWebhookEndpoints.Select(x => x.TenantId).ToListAsync();

        Assert.Equal(new[] { expectedContactId }, contacts);
        Assert.Equal(new[] { expectedActivityId }, activities);
        Assert.Equal(new[] { expectedActivityId }, deliveries);
        Assert.Equal(new[] { expectedActivityId }, outbox);
        Assert.Equal(new[] { expectedActivityId }, notifications);
        Assert.Equal(new[] { tenantId }, endpoints);
    }

    [Fact]
    public async Task UnresolvedTenant_SeesNoTenantOwnedRows()
    {
        var options = new DbContextOptionsBuilder<CrmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;
        await using (var seed = new CrmDbContext(options))
        {
            seed.Tenants.Add(new Tenant { TenantId = 1, Name = "Tenant 1" });
            seed.Contacts.Add(new CntContact { Id = 1, TenantId = 1 });
            seed.Activities.Add(new CrmActivity { Id = 101, TenantId = 1, ContactId = 1, Title = "Activity" });
            await seed.SaveChangesAsync();
        }

        await using var db = new CrmDbContext(options, new TestTenantContext(null));
        Assert.Empty(await db.Contacts.ToListAsync());
        Assert.Empty(await db.Activities.ToListAsync());
        Assert.Empty(await db.ActivityDeliveries.ToListAsync());
        Assert.Empty(await db.OutboxMessages.ToListAsync());
        Assert.Empty(await db.Notifications.ToListAsync());
        Assert.Empty(await db.TenantWebhookEndpoints.ToListAsync());
    }

    private sealed class TestTenantContext(int? tenantId) : ITenantContext
    {
        public int? TenantId { get; } = tenantId;
    }
}
