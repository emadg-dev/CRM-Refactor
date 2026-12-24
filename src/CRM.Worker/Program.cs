using CRM.Core.Contracts;
using CRM.Infrastructure;
using CRM.Worker.Consumers;
using CRM.Worker.Outbox;
using CRM.Worker.Notifications;
using CRM.Worker.Webhooks;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);

var connectionString = builder.Configuration.GetConnectionString("Crm")
    ?? throw new InvalidOperationException("ConnectionStrings:Crm is required.");

builder.Services.AddDbContext<CrmDbContext>(options =>
    options.UseSqlServer(connectionString));

builder.Services.Configure<OutboxPublisherOptions>(
    builder.Configuration.GetSection(OutboxPublisherOptions.SectionName));
builder.Services.Configure<WebhookDeliveryOptions>(
    builder.Configuration.GetSection(WebhookDeliveryOptions.SectionName));
builder.Services.Configure<NotificationRetryOptions>(
    builder.Configuration.GetSection(NotificationRetryOptions.SectionName));

builder.Services.Configure<MassTransitHostOptions>(options =>
{
    options.WaitUntilStarted = true;
    options.StartTimeout = TimeSpan.FromSeconds(30);
});

builder.Services.AddHttpClient("webhooks", client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false
});

builder.Services.AddScoped<WebhookDeliveryProcessor>();
builder.Services.AddScoped<NotificationDeliveryProcessor>();

builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<NotificationConsumer>();
    x.AddConsumer<WebhookConsumer>();

    x.UsingRabbitMq((context, cfg) =>
    {
        var rabbit = builder.Configuration.GetSection("RabbitMq");
        var host = rabbit["Host"] ?? "localhost";
        var virtualHost = rabbit["VirtualHost"] ?? "/";
        var username = rabbit["Username"] ?? "guest";
        var password = rabbit["Password"] ?? "guest";
        var port = rabbit.GetValue<ushort?>("Port") ?? 5672;

        cfg.Host(host, port, virtualHost, h =>
        {
            h.Username(username);
            h.Password(password);
            h.PublisherConfirmation = true;
        });

        cfg.Message<ActivityCreatedV1>(message =>
            message.SetEntityName("activity.events"));

        cfg.Publish<ActivityCreatedV1>(publish =>
        {
            publish.ExchangeType = "topic";
            publish.Durable = true;
        });

        cfg.Send<ActivityCreatedV1>(send =>
            send.UseRoutingKeyFormatter(_ => "activity.created"));

        cfg.DeployPublishTopology = true;

        cfg.ReceiveEndpoint("activity-notifications", endpoint =>
        {
            endpoint.Durable = true;
            endpoint.AutoDelete = false;
            endpoint.ConfigureConsumeTopology = false;
            endpoint.PrefetchCount = 16;
            endpoint.ConcurrentMessageLimit = 8;
            endpoint.UseMessageRetry(retry => retry.Immediate(3));

            endpoint.Bind("activity.events", binding =>
            {
                binding.Durable = true;
                binding.AutoDelete = false;
                binding.ExchangeType = "topic";
                binding.RoutingKey = "activity.created";
            });

            endpoint.ConfigureConsumer<NotificationConsumer>(context);
        });

        cfg.ReceiveEndpoint("activity-webhooks", endpoint =>
        {
            endpoint.Durable = true;
            endpoint.AutoDelete = false;
            endpoint.ConfigureConsumeTopology = false;
            endpoint.PrefetchCount = 8;
            endpoint.ConcurrentMessageLimit = 4;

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

builder.Services.AddHostedService<OutboxPublisherService>();
builder.Services.AddHostedService<WebhookRetryService>();
builder.Services.AddHostedService<NotificationRetryService>();

await builder.Build().RunAsync();
