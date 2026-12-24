using System.Text.Json;
using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using CRM.Worker.Outbox;
using MassTransit;
using MassTransit.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Crm.Tests;

public sealed class OutboxPublisherSqlServerTests
{
    [SqlServerFact]
    public async Task Publisher_MarksOutboxPublishedOnlyAfterBusAcceptsEvent()
    {
        var connectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")
            ?? throw new InvalidOperationException("CRM_TEST_CONNECTION_STRING is required.");
        var options = new DbContextOptionsBuilder<CrmDbContext>()
            .UseSqlServer(connectionString).Options;

        var tenant = new Tenant { Name = "Outbox publisher test tenant", CreatedAt = DateTime.UtcNow };
        var contactId = DateTime.UtcNow.Ticks + Random.Shared.Next(1, 1000);
        long activityId;
        var eventId = Guid.NewGuid();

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
                Title = "Outbox publisher integration test"
            };
            seed.Activities.Add(activity);
            await seed.SaveChangesAsync();
            activityId = activity.Id;

            seed.ActivityDeliveries.AddRange(
                new ActivityDelivery { ActivityId = activityId, Channel = DeliveryChannel.Notification, Status = DeliveryStatus.Pending },
                new ActivityDelivery { ActivityId = activityId, Channel = DeliveryChannel.Webhook, Status = DeliveryStatus.Pending });

            var message = new ActivityCreatedV1(
                eventId, activityId, tenant.TenantId, contactId,
                activity.Title, DateTime.UtcNow);
            seed.OutboxMessages.Add(new OutboxMessage
            {
                EventId = eventId,
                ActivityId = activityId,
                EventType = "ActivityCreated.v1",
                Payload = JsonSerializer.Serialize(message)
            });
            await seed.SaveChangesAsync();
        }

        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<CrmDbContext>(builder => builder.UseSqlServer(connectionString));
            services.AddMassTransitTestHarness(configuration =>
            {
                configuration.AddConsumer<ProbeConsumer>();
                configuration.UsingInMemory((context, bus) => bus.ConfigureEndpoints(context));
            });

            await using var provider = services.BuildServiceProvider(true);
            var harness = provider.GetRequiredService<ITestHarness>();
            await harness.Start();

            var publisher = new OutboxPublisherService(
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<IBus>(),
                Options.Create(new OutboxPublisherOptions
                {
                    PublishingEnabled = true,
                    CleanupEnabled = false,
                    BatchSize = 10,
                    PollingIntervalSeconds = 1,
                    LeaseDurationSeconds = 15,
                    FailureRetryDelaySeconds = 1,
                    RetentionPeriodDays = 30,
                    CleanupIntervalMinutes = 60
                }),
                NullLogger<OutboxPublisherService>.Instance);

            try
            {
                await publisher.StartAsync(CancellationToken.None);
                Assert.True(await harness.Consumed.Any<ActivityCreatedV1>(
                    item => item.Context.Message.EventId == eventId));

                DateTime? publishedAt = null;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (publishedAt is null && !timeout.IsCancellationRequested)
                {
                    await using var verify = new CrmDbContext(options);
                    publishedAt = await verify.OutboxMessages.IgnoreQueryFilters()
                        .Where(x => x.EventId == eventId)
                        .Select(x => x.PublishedAt)
                        .SingleAsync();
                    if (publishedAt is null)
                        await Task.Delay(100, timeout.Token);
                }

                Assert.NotNull(publishedAt);
            }
            finally
            {
                await publisher.StopAsync(CancellationToken.None);
                await harness.Stop();
            }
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

    private sealed class ProbeConsumer : IConsumer<ActivityCreatedV1>
    {
        public Task Consume(ConsumeContext<ActivityCreatedV1> context) => Task.CompletedTask;
    }
}
