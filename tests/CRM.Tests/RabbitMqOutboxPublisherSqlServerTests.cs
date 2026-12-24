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

namespace CRM.Tests;

public sealed class RabbitMqOutboxPublisherSqlServerTests
{
    [RabbitMqSqlServerFact]
    public async Task Publisher_RecoversExpiredLeaseAfterTransientBrokerFailureAndPersistsPublishedAt()
    {
        var connectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")!;
        var host = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_HOST")!;
        var port = ushort.Parse(Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_PORT") ?? "5672");
        var virtualHost = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_VHOST") ?? "/";
        var username = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_USERNAME")!;
        var password = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_PASSWORD")!;

        var options = new DbContextOptionsBuilder<CrmDbContext>()
            .UseSqlServer(connectionString).Options;
        var tenant = new Tenant { Name = "RabbitMQ outbox test tenant", CreatedAt = DateTime.UtcNow };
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
                Title = "RabbitMQ Outbox integration test"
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
                Payload = JsonSerializer.Serialize(message),
                AttemptCount = 1,
                LastError = "Simulated transient RabbitMQ outage before this retry.",
                LeaseUntil = DateTime.UtcNow.AddSeconds(-5)
            });
            await seed.SaveChangesAsync();
        }

        var received = RabbitProbeConsumer.Register(eventId);

        try
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<CrmDbContext>(builder => builder.UseSqlServer(connectionString));
            services.AddMassTransit(configuration =>
            {
                configuration.AddConsumer<RabbitProbeConsumer>();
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
                await received.Task.WaitAsync(TimeSpan.FromSeconds(20));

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

                await using var verifyRecovery = new CrmDbContext(options);
                var recovered = await verifyRecovery.OutboxMessages.IgnoreQueryFilters().AsNoTracking()
                    .SingleAsync(x => x.EventId == eventId);
                Assert.Equal(1, recovered.AttemptCount);
                Assert.Null(recovered.LastError);
                Assert.Null(recovered.LeaseToken);
                Assert.Null(recovered.LeaseUntil);
            }
            finally
            {
                await publisher.StopAsync(CancellationToken.None);
                await busControl.StopAsync();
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

    public sealed class RabbitProbeConsumer : IConsumer<ActivityCreatedV1>
    {
        private static readonly ConcurrentDictionary<Guid, TaskCompletionSource<bool>> Pending = new();

        public static TaskCompletionSource<bool> Register(Guid eventId)
        {
            var source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!Pending.TryAdd(eventId, source))
                throw new InvalidOperationException("The test EventId is already registered.");
            return source;
        }

        public Task Consume(ConsumeContext<ActivityCreatedV1> context)
        {
            if (Pending.TryRemove(context.Message.EventId, out var source))
                source.TrySetResult(true);
            return Task.CompletedTask;
        }
    }
}

internal sealed class RabbitMqSqlServerFactAttribute : FactAttribute
{
    public RabbitMqSqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")))
            Skip = "Set CRM_TEST_CONNECTION_STRING to a migrated, isolated SQL Server test database.";
        else if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_HOST")) ||
                 string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_USERNAME")) ||
                 string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_PASSWORD")))
            Skip = "Set CRM_TEST_RABBITMQ_HOST, CRM_TEST_RABBITMQ_USERNAME and CRM_TEST_RABBITMQ_PASSWORD to a test RabbitMQ broker.";
    }
}
