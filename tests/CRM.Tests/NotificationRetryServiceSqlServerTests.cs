using System.Text.Json;
using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using CRM.Worker.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CRM.Tests;

public sealed class NotificationRetryServiceSqlServerTests
{
    [SqlServerFact]
    public async Task RetryService_RecoversPublishedOutboxDeliveryWithoutRabbitRedelivery()
    {
        var connectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")
            ?? throw new InvalidOperationException("CRM_TEST_CONNECTION_STRING is required.");
        var dbOptions = new DbContextOptionsBuilder<CrmDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        var tenant = new Tenant
        {
            Name = "Notification retry scheduler integration test",
            CreatedAt = DateTime.UtcNow
        };
        var contactId = DateTime.UtcNow.Ticks + Random.Shared.Next(1, 1000);
        var eventId = Guid.NewGuid();
        long activityId;

        await using (var seed = new CrmDbContext(dbOptions))
        {
            seed.Tenants.Add(tenant);
            await seed.SaveChangesAsync();
            seed.Contacts.Add(new CntContact { Id = contactId, TenantId = tenant.TenantId });
            await seed.SaveChangesAsync();

            var activity = new CrmActivity
            {
                TenantId = tenant.TenantId,
                ContactId = contactId,
                Title = "Notification retry scheduler recovery"
            };
            seed.Activities.Add(activity);
            await seed.SaveChangesAsync();
            activityId = activity.Id;

            var message = new ActivityCreatedV1(
                eventId, activityId, tenant.TenantId, contactId, activity.Title, DateTime.UtcNow);

            seed.ActivityDeliveries.Add(new ActivityDelivery
            {
                ActivityId = activityId,
                Channel = DeliveryChannel.Notification,
                Status = DeliveryStatus.Pending,
                AttemptCount = 0
            });
            seed.OutboxMessages.Add(new OutboxMessage
            {
                EventId = eventId,
                ActivityId = activityId,
                EventType = "ActivityCreated.v1",
                Payload = JsonSerializer.Serialize(message),
                PublishedAt = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<CrmDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<NotificationDeliveryProcessor>();
        await using var provider = services.BuildServiceProvider();

        var retryService = new NotificationRetryService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new NotificationRetryOptions
            {
                PollingIntervalSeconds = 1,
                BatchSize = 10
            }),
            NullLogger<NotificationRetryService>.Instance);

        try
        {
            await retryService.StartAsync(CancellationToken.None);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            ActivityDelivery? completedDelivery = null;
            var notificationCount = 0;

            while (!timeout.IsCancellationRequested)
            {
                await using var verify = new CrmDbContext(dbOptions);
                completedDelivery = await verify.ActivityDeliveries.IgnoreQueryFilters()
                    .AsNoTracking()
                    .SingleAsync(delivery =>
                        delivery.ActivityId == activityId &&
                        delivery.Channel == DeliveryChannel.Notification);
                notificationCount = await verify.Notifications.IgnoreQueryFilters()
                    .CountAsync(notification => notification.ActivityId == activityId);

                if (completedDelivery.Status == DeliveryStatus.Done && notificationCount == 1)
                    break;

                await Task.Delay(100, timeout.Token);
            }

            Assert.NotNull(completedDelivery);
            Assert.Equal(DeliveryStatus.Done, completedDelivery.Status);
            Assert.Equal(1, completedDelivery.AttemptCount);
            Assert.NotNull(completedDelivery.CompletedAt);
            Assert.Equal(1, notificationCount);
        }
        finally
        {
            await retryService.StopAsync(CancellationToken.None);
            await CleanupAsync(dbOptions, tenant.TenantId);
        }
    }

    private static async Task CleanupAsync(DbContextOptions<CrmDbContext> options, int tenantId)
    {
        await using var db = new CrmDbContext(options);
        var activityIds = await db.Activities.IgnoreQueryFilters()
            .Where(activity => activity.TenantId == tenantId)
            .Select(activity => activity.Id)
            .ToArrayAsync();

        if (activityIds.Length > 0)
        {
            await db.Notifications.IgnoreQueryFilters()
                .Where(notification => activityIds.Contains(notification.ActivityId))
                .ExecuteDeleteAsync();
            await db.OutboxMessages.IgnoreQueryFilters()
                .Where(message => activityIds.Contains(message.ActivityId))
                .ExecuteDeleteAsync();
            await db.ActivityDeliveries.IgnoreQueryFilters()
                .Where(delivery => activityIds.Contains(delivery.ActivityId))
                .ExecuteDeleteAsync();
            await db.Activities.IgnoreQueryFilters()
                .Where(activity => activityIds.Contains(activity.Id))
                .ExecuteDeleteAsync();
        }

        await db.TenantWebhookEndpoints.IgnoreQueryFilters()
            .Where(endpoint => endpoint.TenantId == tenantId)
            .ExecuteDeleteAsync();
        await db.Contacts.IgnoreQueryFilters()
            .Where(contact => contact.TenantId == tenantId)
            .ExecuteDeleteAsync();
        await db.Tenants.IgnoreQueryFilters()
            .Where(item => item.TenantId == tenantId)
            .ExecuteDeleteAsync();
    }
}