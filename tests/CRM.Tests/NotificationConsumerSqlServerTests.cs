using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using CRM.Worker.Consumers;
using CRM.Worker.Notifications;
using MassTransit;
using MassTransit.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CRM.Tests;

public sealed class NotificationConsumerSqlServerTests
{
    [SqlServerFact]
    public async Task ConsumeAsync_IsIdempotentAcrossDuplicateEvents()
    {
        var connectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")
            ?? throw new InvalidOperationException("CRM_TEST_CONNECTION_STRING is required.");
        var options = new DbContextOptionsBuilder<CrmDbContext>()
            .UseSqlServer(connectionString).Options;

        var tenant = new Tenant { Name = "Notification consumer test tenant", CreatedAt = DateTime.UtcNow };
        var contactId = DateTime.UtcNow.Ticks + Random.Shared.Next(1, 1000);
        long activityId;
        await using (var seed = new CrmDbContext(options))
        {
            seed.Tenants.Add(tenant);
            await seed.SaveChangesAsync();
            seed.Contacts.Add(new CntContact { Id = contactId, TenantId = tenant.TenantId });
            await seed.SaveChangesAsync();

            var activity = new CrmActivity
            {
                TenantId = tenant.TenantId,
                ContactId = contactId,
                Title = "Notification consumer integration test"
            };
            seed.Activities.Add(activity);
            await seed.SaveChangesAsync();
            activityId = activity.Id;

            seed.ActivityDeliveries.Add(new ActivityDelivery
            {
                ActivityId = activityId,
                Channel = DeliveryChannel.Notification,
                Status = DeliveryStatus.Pending
            });
            await seed.SaveChangesAsync();
        }

        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<CrmDbContext>(builder => builder.UseSqlServer(connectionString));
            services.AddScoped<NotificationDeliveryProcessor>();
            services.AddMassTransitTestHarness(configuration =>
            {
                configuration.AddConsumer<NotificationConsumer>();
                configuration.UsingInMemory((context, bus) => bus.ConfigureEndpoints(context));
            });

            await using var provider = services.BuildServiceProvider(true);
            var harness = provider.GetRequiredService<ITestHarness>();
            await harness.Start();

            try
            {
                var first = new ActivityCreatedV1(
                    Guid.NewGuid(), activityId, tenant.TenantId, contactId,
                    "Notification consumer integration test", DateTime.UtcNow);
                var duplicate = first with { EventId = Guid.NewGuid() };

                await harness.Bus.Publish(first);
                Assert.True(await harness.Consumed.Any<ActivityCreatedV1>(
                    item => item.Context.Message.EventId == first.EventId));

                await harness.Bus.Publish(duplicate);
                Assert.True(await harness.Consumed.Any<ActivityCreatedV1>(
                    item => item.Context.Message.EventId == duplicate.EventId));
            }
            finally
            {
                await harness.Stop();
            }

            await using var verify = new CrmDbContext(options);
            var delivery = await verify.ActivityDeliveries.IgnoreQueryFilters()
                .AsNoTracking().SingleAsync(x =>
                    x.ActivityId == activityId && x.Channel == DeliveryChannel.Notification);
            var notifications = await verify.Notifications.IgnoreQueryFilters()
                .CountAsync(x => x.ActivityId == activityId);

            Assert.Equal(DeliveryStatus.Done, delivery.Status);
            Assert.Equal(1, delivery.AttemptCount);
            Assert.Equal(1, notifications);
        }
        finally
        {
            await CleanupAsync(options, tenant.TenantId);
        }
    }

    private static async Task CleanupAsync(DbContextOptions<CrmDbContext> options, int tenantId)
    {
        await using var db = new CrmDbContext(options);
        var ids = await db.Activities.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId).Select(x => x.Id).ToArrayAsync();
        if (ids.Length > 0)
        {
            await db.Notifications.IgnoreQueryFilters().Where(x => ids.Contains(x.ActivityId)).ExecuteDeleteAsync();
            await db.OutboxMessages.IgnoreQueryFilters().Where(x => ids.Contains(x.ActivityId)).ExecuteDeleteAsync();
            await db.ActivityDeliveries.IgnoreQueryFilters().Where(x => ids.Contains(x.ActivityId)).ExecuteDeleteAsync();
            await db.Activities.IgnoreQueryFilters().Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync();
        }
        await db.TenantWebhookEndpoints.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync();
        await db.Contacts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync();
        await db.Tenants.Where(x => x.TenantId == tenantId).ExecuteDeleteAsync();
    }

    [SqlServerFact]
    public async Task ConsumeAsync_RollsBackWhenNotificationInsertFails_AndSucceedsOnRedelivery()
    {
        var connectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")
            ?? throw new InvalidOperationException("CRM_TEST_CONNECTION_STRING is required.");
        var options = new DbContextOptionsBuilder<CrmDbContext>()
            .UseSqlServer(connectionString).Options;

        var tenant = new Tenant { Name = "Notification rollback test tenant", CreatedAt = DateTime.UtcNow };
        var contactId = DateTime.UtcNow.Ticks + Random.Shared.Next(1, 1000);
        long activityId;
        await using (var seed = new CrmDbContext(options))
        {
            seed.Tenants.Add(tenant);
            await seed.SaveChangesAsync();
            seed.Contacts.Add(new CntContact { Id = contactId, TenantId = tenant.TenantId });
            await seed.SaveChangesAsync();
            var activity = new CrmActivity
            {
                TenantId = tenant.TenantId,
                ContactId = contactId,
                Title = "Notification rollback integration test"
            };
            seed.Activities.Add(activity);
            await seed.SaveChangesAsync();
            activityId = activity.Id;
            seed.ActivityDeliveries.Add(new ActivityDelivery
            {
                ActivityId = activityId,
                Channel = DeliveryChannel.Notification,
                Status = DeliveryStatus.Pending
            });
            await seed.SaveChangesAsync();
        }

        var triggerName = "TR_CrmTests_NotificationFailure_" + Guid.NewGuid().ToString("N");
        var triggerCreated = false;
        try
        {
            await using (var ddl = new CrmDbContext(options))
            {
#pragma warning disable EF1002 // Test-only trigger identifier is GUID-generated; ActivityId is a generated bigint.
                await ddl.Database.ExecuteSqlRawAsync(
                    $"CREATE TRIGGER [dbo].[{triggerName}] ON [dbo].[Notification] AFTER INSERT AS BEGIN IF EXISTS (SELECT 1 FROM inserted WHERE ActivityId = {activityId}) THROW 51000, 'Injected notification insert failure for integration test.', 1; END;");
#pragma warning restore EF1002
                triggerCreated = true;
            }

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<CrmDbContext>(builder => builder.UseSqlServer(connectionString));
            services.AddScoped<NotificationDeliveryProcessor>();
            services.AddMassTransitTestHarness(configuration =>
            {
                configuration.AddConsumer<NotificationConsumer>();
                configuration.UsingInMemory((context, bus) => bus.ConfigureEndpoints(context));
            });

            await using var provider = services.BuildServiceProvider(true);
            var harness = provider.GetRequiredService<ITestHarness>();
            await harness.Start();

            try
            {
                var message = new ActivityCreatedV1(
                    Guid.NewGuid(), activityId, tenant.TenantId, contactId,
                    "Notification rollback integration test", DateTime.UtcNow);

                await harness.Bus.Publish(message);
                Assert.True(await harness.Published.Any<Fault<ActivityCreatedV1>>(
                    item => item.Context.Message.Message.EventId == message.EventId));

                await using (var verifyFailure = new CrmDbContext(options))
                {
                    var failedDelivery = await verifyFailure.ActivityDeliveries.IgnoreQueryFilters()
                        .AsNoTracking().SingleAsync(x =>
                            x.ActivityId == activityId && x.Channel == DeliveryChannel.Notification);
                    Assert.Equal(DeliveryStatus.Pending, failedDelivery.Status);
                    Assert.Equal(0, failedDelivery.AttemptCount);
                    Assert.Equal(0, await verifyFailure.Notifications.IgnoreQueryFilters()
                        .CountAsync(x => x.ActivityId == activityId));
                }

                await using (var ddl = new CrmDbContext(options))
                {
#pragma warning disable EF1002 // Trigger identifier was generated from a GUID above.
                    await ddl.Database.ExecuteSqlRawAsync($"DROP TRIGGER [dbo].[{triggerName}]");
#pragma warning restore EF1002
                    triggerCreated = false;
                }

                await harness.Bus.Publish(message);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var completed = false;
                while (!completed && !timeout.IsCancellationRequested)
                {
                    await using var verify = new CrmDbContext(options);
                    var status = await verify.ActivityDeliveries.IgnoreQueryFilters()
                        .Where(x => x.ActivityId == activityId && x.Channel == DeliveryChannel.Notification)
                        .Select(x => x.Status).SingleAsync();
                    var notificationCount = await verify.Notifications.IgnoreQueryFilters()
                        .CountAsync(x => x.ActivityId == activityId);
                    completed = status == DeliveryStatus.Done && notificationCount == 1;
                    if (!completed)
                        await Task.Delay(100, timeout.Token);
                }

                Assert.True(completed);
                await using var finalVerify = new CrmDbContext(options);
                var finalDelivery = await finalVerify.ActivityDeliveries.IgnoreQueryFilters()
                    .AsNoTracking().SingleAsync(x =>
                        x.ActivityId == activityId && x.Channel == DeliveryChannel.Notification);
                Assert.Equal(DeliveryStatus.Done, finalDelivery.Status);
                Assert.Equal(1, finalDelivery.AttemptCount);
            }
            finally
            {
                await harness.Stop();
            }
        }
        finally
        {
            if (triggerCreated)
            {
                await using var ddl = new CrmDbContext(options);
#pragma warning disable EF1002 // Trigger identifier was generated from a GUID above.
                await ddl.Database.ExecuteSqlRawAsync($"DROP TRIGGER IF EXISTS [dbo].[{triggerName}]");
#pragma warning restore EF1002
            }
            await CleanupAsync(options, tenant.TenantId);
        }
    }


}
