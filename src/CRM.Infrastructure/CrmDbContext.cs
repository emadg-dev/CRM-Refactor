using CRM.Core.Entities;
using CRM.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace CRM.Infrastructure;

public class CrmDbContext(
    DbContextOptions<CrmDbContext> options,
    ITenantContext? tenantContext = null) : DbContext(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<CrmActivity> Activities => Set<CrmActivity>();
    public DbSet<CntContact> Contacts => Set<CntContact>();
    public DbSet<ActivityDelivery> ActivityDeliveries => Set<ActivityDelivery>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<TenantWebhookEndpoint> TenantWebhookEndpoints => Set<TenantWebhookEndpoint>();

    /// <summary>
    /// Null until a trusted tenant has been resolved for this DbContext scope.
    /// </summary>
    public int? CurrentTenantId => tenantContext?.TenantId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CrmDbContext).Assembly);

        // Nullable equality translates to SQL equality; null therefore exposes no tenant-owned rows.
        modelBuilder.Entity<CntContact>()
            .HasQueryFilter(contact => contact.TenantId == CurrentTenantId);

        modelBuilder.Entity<CrmActivity>()
            .HasQueryFilter(activity => activity.TenantId == CurrentTenantId);

        modelBuilder.Entity<TenantWebhookEndpoint>()
            .HasQueryFilter(endpoint => endpoint.TenantId == CurrentTenantId);

        // These entities inherit their tenant ownership through the Activity relationship.
        modelBuilder.Entity<ActivityDelivery>()
            .HasQueryFilter(delivery =>
                Activities.Any(activity =>
                    activity.Id == delivery.ActivityId &&
                    activity.TenantId == CurrentTenantId));

        modelBuilder.Entity<OutboxMessage>()
            .HasQueryFilter(message =>
                Activities.Any(activity =>
                    activity.Id == message.ActivityId &&
                    activity.TenantId == CurrentTenantId));

        modelBuilder.Entity<Notification>()
            .HasQueryFilter(notification =>
                Activities.Any(activity =>
                    activity.Id == notification.ActivityId &&
                    activity.TenantId == CurrentTenantId));
    }
}
