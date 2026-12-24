using System.Collections.Concurrent;
using System.Text.Json;
using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using CRM.Worker.Outbox;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Crm.Tests;

public sealed class OutboxPublisherConcurrencySqlServerTests
{
    [RabbitMqSqlServerFact]
    public async Task TwoPublishers_ClaimDisjointBatchesAndPublishEveryEventOnce()
    {
        const int eventCount = 20;
        var connectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")!;
        var host = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_HOST")!;
        var port = ushort.Parse(Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_PORT") ?? "5672");
        var virtualHost = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_VHOST") ?? "/";
        var username = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_USERNAME")!;
        var password = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_PASSWORD")!;

        var options = new DbContextOptionsBuilder<CrmDbContext>().UseSqlServer(connectionString).Options;
        var tenant = new Tenant { Name = "Concurrent Outbox publishers test tenant", CreatedAt = DateTime.UtcNow };
        var contactId = DateTime.UtcNow.Ticks + Random.Shared.Next(1, 1000);
        var eventIds = Enumerable.Range(0, eventCount).Select(_ => Guid.NewGuid()).ToArray();

        await using (var seed = new CrmDbContext(options))
        {
            seed.Tenants.Add(tenant);
            await seed.SaveChangesAsync();
            seed.Contacts.Add(new CntContact { Id = contactId, TenantId = tenant.TenantId });
            await seed.SaveChangesAsync();

            var activities = Enumerable.Range(0, eventCount).Select(index => new CrmActivity
            {
                TenantId = tenant.TenantId,
                ContactId = contactId,
                Title = $"Concurrent Outbox message {index}"
            }).ToArray();
            seed.Activities.AddRange(activities);
            await seed.SaveChangesAsync();

            for (var index = 0; index < activities.Length; index++)
            {
                var activity = activities[index];
                seed.ActivityDeliveries.AddRange(
                    new ActivityDelivery { ActivityId = activity.Id, Channel = DeliveryChannel.Notification, Status = DeliveryStatus.Pending },
                    new ActivityDelivery { ActivityId = activity.Id, Channel = DeliveryChannel.Webhook, Status = DeliveryStatus.Pending });
                seed.OutboxMessages.Add(new OutboxMessage
                {
                    EventId = eventIds[index],
                    ActivityId = activity.Id,
                    EventType = "ActivityCreated.v1",
                    Payload = JsonSerializer.Serialize(new ActivityCreatedV1(
                        eventIds[index], activity.Id, tenant.TenantId, contactId, activity.Title, DateTime.UtcNow))
                });
            }

            await seed.SaveChangesAsync();
        }

        ConcurrentProbeConsumer.Register(eventIds);

        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<CrmDbContext>(builder => builder.UseSqlServer(connectionString));
            services.AddMassTransit(configuration =>
            {
                configuration.AddConsumer<ConcurrentProbeConsumer>();
                configuration.UsingRabbitMq((context, bus) =>
                {
                    bus.Host(host, port, virtualHost, hostConfig =>
                    {
                        hostConfig.Username(username);
                        hostConfig.Password(password);
                    });
                    bus.ConfigureEndpoints(context);
                });
            });

            await using var provider = services.BuildServiceProvider(true);
            var busControl = provider.GetRequiredService<IBusControl>();
            await busControl.StartAsync();

            var publisherOptions = Options.Create(new OutboxPublisherOptions
            {
                PublishingEnabled = true,
                CleanupEnabled = false,
                BatchSize = 3,
                PollingIntervalSeconds = 1,
                LeaseDurationSeconds = 15,
                FailureRetryDelaySeconds = 1,
                RetentionPeriodDays = 30,
                CleanupIntervalMinutes = 60
            });

            var firstPublisher = new OutboxPublisherService(
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<IBus>(),
                publisherOptions,
                NullLogger<OutboxPublisherService>.Instance);
            var secondPublisher = new OutboxPublisherService(
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<IBus>(),
                publisherOptions,
                NullLogger<OutboxPublisherService>.Instance);

            try
            {
                await firstPublisher.StartAsync(CancellationToken.None);
                await secondPublisher.StartAsync(CancellationToken.None);

                await ConcurrentProbeConsumer.AllReceived.Task.WaitAsync(TimeSpan.FromSeconds(45));
                // Keep the consumers active briefly after the final distinct EventId to catch late duplicates.
                await Task.Delay(TimeSpan.FromSeconds(2));

                await firstPublisher.StopAsync(CancellationToken.None);
                await secondPublisher.StopAsync(CancellationToken.None);

                var counts = ConcurrentProbeConsumer.GetCounts();
                Assert.Equal(eventCount, counts.Count);
                Assert.All(eventIds, eventId => Assert.Equal(1, counts[eventId]));

                await using var verify = new CrmDbContext(options);
                var outboxRows = await verify.OutboxMessages.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => eventIds.Contains(x.EventId)).ToListAsync();
                Assert.Equal(eventCount, outboxRows.Count);
                Assert.All(outboxRows, row =>
                {
                    Assert.NotNull(row.PublishedAt);
                    Assert.Null(row.LeaseToken);
                });
            }
            finally
            {
                await firstPublisher.StopAsync(CancellationToken.None);
                await secondPublisher.StopAsync(CancellationToken.None);
                await busControl.StopAsync();
            }
        }
        finally
        {
            ConcurrentProbeConsumer.Reset();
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

    public sealed class ConcurrentProbeConsumer : IConsumer<ActivityCreatedV1>
    {
        private static readonly ConcurrentDictionary<Guid, int> Counts = new();
        private static HashSet<Guid> Expected = [];
        private static TaskCompletionSource<bool> Completion = NewCompletion();

        public static TaskCompletionSource<bool> AllReceived => Completion;

        public static void Register(IEnumerable<Guid> eventIds)
        {
            Counts.Clear();
            Expected = eventIds.ToHashSet();
            Completion = NewCompletion();
        }

        public static IReadOnlyDictionary<Guid, int> GetCounts() => new Dictionary<Guid, int>(Counts);

        public static void Reset()
        {
            Counts.Clear();
            Expected.Clear();
            Completion = NewCompletion();
        }

        public Task Consume(ConsumeContext<ActivityCreatedV1> context)
        {
            var eventId = context.Message.EventId;
            if (Expected.Contains(eventId))
            {
                Counts.AddOrUpdate(eventId, 1, (_, current) => current + 1);
                if (Counts.Count == Expected.Count && Expected.All(id => Counts.ContainsKey(id)))
                    Completion.TrySetResult(true);
            }

            return Task.CompletedTask;
        }

        private static TaskCompletionSource<bool> NewCompletion() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
