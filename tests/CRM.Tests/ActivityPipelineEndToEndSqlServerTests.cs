using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CRM.Api.Features.Activities;
using CRM.Api.Features.Tenancy;
using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using CRM.Infrastructure.Tenancy;
using CRM.Worker.Consumers;
using CRM.Worker.Notifications;
using CRM.Worker.Outbox;
using CRM.Worker.Webhooks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using MassTransit;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CRM.Tests;

public sealed class ActivityPipelineEndToEndSqlServerTests
{
    [RabbitMqSqlServerFact]
    public async Task HttpApi_PersistsOutbox_PublishesToRabbitMq_AndCompletesNotificationAndWebhook()
    {
        var connectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")!;
        var rabbitHost = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_HOST")!;
        var rabbitPort = ushort.Parse(Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_PORT") ?? "5672");
        var rabbitVhost = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_VHOST") ?? "/";
        var rabbitUser = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_USERNAME")!;
        var rabbitPassword = Environment.GetEnvironmentVariable("CRM_TEST_RABBITMQ_PASSWORD")!;
        var dbOptions = new DbContextOptionsBuilder<CrmDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        var tenant = new Tenant { Name = "End-to-end pipeline test", CreatedAt = DateTime.UtcNow };
        var contactId = DateTime.UtcNow.Ticks + Random.Shared.Next(1, 1000);
        await using (var seed = new CrmDbContext(dbOptions))
        {
            seed.Tenants.Add(tenant);
            await seed.SaveChangesAsync();
            seed.Contacts.Add(new CntContact { Id = contactId, TenantId = tenant.TenantId });
            await seed.SaveChangesAsync();
        }

        using var receiver = new FakeWebhookReceiver();
        await receiver.StartAsync();
        await using (var configureWebhook = new CrmDbContext(dbOptions))
        {
            configureWebhook.TenantWebhookEndpoints.Add(new TenantWebhookEndpoint
            {
                TenantId = tenant.TenantId,
                Url = receiver.Url,
                IsEnabled = true
            });
            await configureWebhook.SaveChangesAsync();
        }

        var notificationQueue = "crm-e2e-notifications-" + Guid.NewGuid().ToString("N");
        var webhookQueue = "crm-e2e-webhooks-" + Guid.NewGuid().ToString("N");

        var workerServices = new ServiceCollection();
        workerServices.AddLogging();
        workerServices.AddDbContext<CrmDbContext>(options => options.UseSqlServer(connectionString));
        workerServices.AddHttpClient("webhooks", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        workerServices.AddScoped<NotificationDeliveryProcessor>();
        workerServices.AddScoped<WebhookDeliveryProcessor>();
        workerServices.AddMassTransit(registration =>
        {
            registration.AddConsumer<NotificationConsumer>();
            registration.AddConsumer<WebhookConsumer>();
            registration.UsingRabbitMq((context, bus) =>
            {
                bus.Host(rabbitHost, rabbitPort, rabbitVhost, host =>
                {
                    host.Username(rabbitUser);
                    host.Password(rabbitPassword);
                    host.PublisherConfirmation = true;
                });

                bus.Message<ActivityCreatedV1>(message => message.SetEntityName("activity.events"));
                bus.Publish<ActivityCreatedV1>(publish =>
                {
                    publish.ExchangeType = "topic";
                    publish.Durable = true;
                });
                bus.Send<ActivityCreatedV1>(send =>
                    send.UseRoutingKeyFormatter(_ => "activity.created"));
                bus.DeployPublishTopology = true;

                bus.ReceiveEndpoint(notificationQueue, endpoint =>
                {
                    endpoint.Durable = false;
                    endpoint.AutoDelete = true;
                    endpoint.ConfigureConsumeTopology = false;
                    endpoint.Bind("activity.events", binding =>
                    {
                        binding.Durable = true;
                        binding.AutoDelete = false;
                        binding.ExchangeType = "topic";
                        binding.RoutingKey = "activity.created";
                    });
                    endpoint.ConfigureConsumer<NotificationConsumer>(context);
                });

                bus.ReceiveEndpoint(webhookQueue, endpoint =>
                {
                    endpoint.Durable = false;
                    endpoint.AutoDelete = true;
                    endpoint.ConfigureConsumeTopology = false;
                    endpoint.Bind("activity.events", binding =>
                    {
                        binding.Durable = true;
                        binding.AutoDelete = false;
                        binding.ExchangeType = "topic";
                        binding.RoutingKey = "activity.created";
                    });
                    endpoint.ConfigureConsumer<WebhookConsumer>(context);
                });
            });
        });

        await using var workerProvider = workerServices.BuildServiceProvider();
        var busControl = workerProvider.GetRequiredService<IBusControl>();
        var publisher = new OutboxPublisherService(
            workerProvider.GetRequiredService<IServiceScopeFactory>(),
            workerProvider.GetRequiredService<IBus>(),
            Options.Create(new OutboxPublisherOptions
            {
                PublishingEnabled = true,
                CleanupEnabled = false,
                BatchSize = 10,
                PollingIntervalSeconds = 1,
                LeaseDurationSeconds = 30,
                FailureRetryDelaySeconds = 1,
                RetentionPeriodDays = 30,
                CleanupIntervalMinutes = 60
            }),
            NullLogger<OutboxPublisherService>.Instance);

        var apiBuilder = WebApplication.CreateBuilder();
        apiBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        apiBuilder.Services.AddDbContext<CrmDbContext>(options => options.UseSqlServer(connectionString));
        apiBuilder.Services.AddScoped<ActivityRegistrationService>();
        apiBuilder.Services.AddScoped<TenantContext>();
        apiBuilder.Services.AddScoped<ITenantContext>(services => services.GetRequiredService<TenantContext>());
        apiBuilder.Services.AddScoped<TenantContextMiddleware>();
        var api = apiBuilder.Build();
        api.UseRouting();
        api.UseMiddleware<TenantContextMiddleware>();
        api.MapActivityEndpoints();

        try
        {
            await busControl.StartAsync();
            await publisher.StartAsync(CancellationToken.None);
            await api.StartAsync();

            var address = api.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var http = new HttpClient { BaseAddress = new Uri(address) };
            using var request = new HttpRequestMessage(HttpMethod.Post, "/activities")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { ContactId = contactId, Title = "End-to-end customer meeting" }),
                    Encoding.UTF8,
                    "application/json")
            };
            request.Headers.Add("X-Tenant-Id", tenant.TenantId.ToString());
            request.Headers.Add("Idempotency-Key", "e2e-" + Guid.NewGuid().ToString("N"));

            using var response = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var created = await response.Content.ReadFromJsonAsync<RegisterActivityResponse>();
            Assert.NotNull(created);

            var receivedWebhook = await receiver.Received.Task.WaitAsync(TimeSpan.FromSeconds(45));
            Assert.Equal(tenant.TenantId.ToString(), receivedWebhook.TenantId);
            Assert.Equal("ActivityCreated.v1", receivedWebhook.EventType);
            Assert.False(string.IsNullOrWhiteSpace(receivedWebhook.EventId));
            Assert.Contains("End-to-end customer meeting", receivedWebhook.Body, StringComparison.Ordinal);

            var deadline = DateTime.UtcNow.AddSeconds(30);
            ActivityDelivery[]? deliveries = null;
            OutboxMessage? outbox = null;
            while (DateTime.UtcNow < deadline)
            {
                await using var verify = new CrmDbContext(dbOptions);
                deliveries = await verify.ActivityDeliveries.IgnoreQueryFilters().AsNoTracking()
                    .Where(item => item.ActivityId == created.ActivityId)
                    .OrderBy(item => item.Channel)
                    .ToArrayAsync();
                outbox = await verify.OutboxMessages.IgnoreQueryFilters().AsNoTracking()
                    .SingleAsync(item => item.ActivityId == created.ActivityId);
                if (deliveries.Length == 2 &&
                    deliveries.All(item => item.Status == DeliveryStatus.Done) &&
                    outbox.PublishedAt is not null)
                    break;
                await Task.Delay(200);
            }

            Assert.NotNull(deliveries);
            Assert.Equal(2, deliveries.Length);
            Assert.All(deliveries, delivery => Assert.Equal(DeliveryStatus.Done, delivery.Status));
            Assert.NotNull(outbox?.PublishedAt);

            await using var finalVerify = new CrmDbContext(dbOptions);
            Assert.Equal(1, await finalVerify.Notifications.IgnoreQueryFilters()
                .CountAsync(item => item.ActivityId == created.ActivityId));
        }
        finally
        {
            await publisher.StopAsync(CancellationToken.None);
            await busControl.StopAsync();
            await api.StopAsync();
            await api.DisposeAsync();
            await CleanupAsync(dbOptions, tenant.TenantId);
        }
    }

    private static async Task CleanupAsync(DbContextOptions<CrmDbContext> options, int tenantId)
    {
        await using var db = new CrmDbContext(options);
        var activityIds = await db.Activities.IgnoreQueryFilters()
            .Where(item => item.TenantId == tenantId)
            .Select(item => item.Id)
            .ToArrayAsync();
        if (activityIds.Length > 0)
        {
            await db.Notifications.IgnoreQueryFilters().Where(item => activityIds.Contains(item.ActivityId)).ExecuteDeleteAsync();
            await db.OutboxMessages.IgnoreQueryFilters().Where(item => activityIds.Contains(item.ActivityId)).ExecuteDeleteAsync();
            await db.ActivityDeliveries.IgnoreQueryFilters().Where(item => activityIds.Contains(item.ActivityId)).ExecuteDeleteAsync();
            await db.Activities.IgnoreQueryFilters().Where(item => activityIds.Contains(item.Id)).ExecuteDeleteAsync();
        }
        await db.TenantWebhookEndpoints.IgnoreQueryFilters().Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
        await db.Contacts.IgnoreQueryFilters().Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
        await db.Tenants.Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
    }

    private sealed class FakeWebhookReceiver : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _stop = new();
        private Task? _loop;

        public TaskCompletionSource<ReceivedWebhook> Received { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task StartAsync()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            Url = $"http://127.0.0.1:{port}/events";
            _loop = RunAsync(_stop.Token);
            await Task.Yield();
        }

        public string Url { get; private set; } = string.Empty;

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync().WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (HttpListenerException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                using (var reader = new StreamReader(context.Request.InputStream, context.Request.ContentEncoding))
                {
                    var body = await reader.ReadToEndAsync(cancellationToken);
                    var received = new ReceivedWebhook(
                        context.Request.Headers["X-Tenant-Id"] ?? string.Empty,
                        context.Request.Headers["X-Event-Type"] ?? string.Empty,
                        context.Request.Headers["X-Event-Id"] ?? string.Empty,
                        body);
                    Received.TrySetResult(received);
                    context.Response.StatusCode = (int)HttpStatusCode.OK;
                    context.Response.Close();
                }
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            if (_listener.IsListening)
                _listener.Stop();
            _listener.Close();
            try { _loop?.GetAwaiter().GetResult(); } catch { }
            _stop.Dispose();
        }
    }

    private sealed record ReceivedWebhook(string TenantId, string EventType, string EventId, string Body);
}
