using System.Net;
using System.Text.Json;
using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using CRM.Worker.Webhooks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CRM.Tests;

public sealed class WebhookRetryServiceSqlServerTests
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
            Name = "Webhook retry scheduler integration test",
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
                Title = "Webhook retry scheduler recovery"
            };
            seed.Activities.Add(activity);
            await seed.SaveChangesAsync();
            activityId = activity.Id;

            var message = new ActivityCreatedV1(
                eventId, activityId, tenant.TenantId, contactId, activity.Title, DateTime.UtcNow);

            seed.ActivityDeliveries.Add(new ActivityDelivery
            {
                ActivityId = activityId,
                Channel = DeliveryChannel.Webhook,
                Status = DeliveryStatus.Pending,
                AttemptCount = 0
            });
            seed.TenantWebhookEndpoints.Add(new TenantWebhookEndpoint
            {
                TenantId = tenant.TenantId,
                Url = "https://webhook.test/events",
                IsEnabled = true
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

        var handler = new SuccessHandler();
        var deliveryOptions = new WebhookDeliveryOptions
        {
            MaxAttempts = 5,
            HttpTimeoutSeconds = 5,
            LeaseDurationSeconds = 15,
            RetryBaseDelaySeconds = 1,
            PollingIntervalSeconds = 1,
            BatchSize = 10
        };

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<CrmDbContext>(options => options.UseSqlServer(connectionString));
        services.AddHttpClient("webhooks")
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        services.Configure<WebhookDeliveryOptions>(options =>
        {
            options.MaxAttempts = deliveryOptions.MaxAttempts;
            options.HttpTimeoutSeconds = deliveryOptions.HttpTimeoutSeconds;
            options.LeaseDurationSeconds = deliveryOptions.LeaseDurationSeconds;
            options.RetryBaseDelaySeconds = deliveryOptions.RetryBaseDelaySeconds;
            options.PollingIntervalSeconds = deliveryOptions.PollingIntervalSeconds;
            options.BatchSize = deliveryOptions.BatchSize;
        });
        services.AddScoped<WebhookDeliveryProcessor>();

        try
        {
            await using var provider = services.BuildServiceProvider();
            var retryService = new WebhookRetryService(
                provider.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(deliveryOptions),
                NullLogger<WebhookRetryService>.Instance);

            try
            {
                await retryService.StartAsync(CancellationToken.None);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                ActivityDelivery? completedDelivery = null;

                while (!timeout.IsCancellationRequested)
                {
                    await using var verify = new CrmDbContext(dbOptions);
                    completedDelivery = await verify.ActivityDeliveries.IgnoreQueryFilters()
                        .AsNoTracking()
                        .SingleAsync(delivery =>
                            delivery.ActivityId == activityId &&
                            delivery.Channel == DeliveryChannel.Webhook);

                    if (completedDelivery.Status == DeliveryStatus.Done)
                        break;

                    await Task.Delay(100, timeout.Token);
                }

                Assert.NotNull(completedDelivery);
                Assert.Equal(DeliveryStatus.Done, completedDelivery.Status);
                Assert.Equal(1, completedDelivery.AttemptCount);
                Assert.NotNull(completedDelivery.CompletedAt);
                Assert.Equal(1, handler.RequestCount);
            }
            finally
            {
                await retryService.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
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

    private sealed class SuccessHandler : HttpMessageHandler
    {
        private int _requestCount;

        public int RequestCount => Volatile.Read(ref _requestCount);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}