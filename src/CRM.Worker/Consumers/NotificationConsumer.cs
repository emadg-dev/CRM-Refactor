using CRM.Core.Contracts;
using CRM.Worker.Notifications;
using MassTransit;

namespace CRM.Worker.Consumers;

public sealed class NotificationConsumer(
    NotificationDeliveryProcessor deliveryProcessor) : IConsumer<ActivityCreatedV1>
{
    public Task Consume(ConsumeContext<ActivityCreatedV1> context) =>
        deliveryProcessor.ProcessAsync(context.Message, context.CancellationToken);
}
