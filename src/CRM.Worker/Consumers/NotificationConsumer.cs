using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CRM.Worker.Consumers;

public sealed class NotificationConsumer(
    CrmDbContext db,
    ILogger<NotificationConsumer> logger) : IConsumer<ActivityCreatedV1>
{
    public async Task Consume(ConsumeContext<ActivityCreatedV1> context)
    {
        var message = context.Message;

        await using var transaction = await db.Database.BeginTransactionAsync(context.CancellationToken);

        var activityTenantId = await db.Activities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(activity => activity.Id == message.ActivityId)
            .Select(activity => (int?)activity.TenantId)
            .SingleOrDefaultAsync(context.CancellationToken);

        if (activityTenantId != message.TenantId)
        {
            throw new InvalidOperationException(
                $"Activity {message.ActivityId} does not belong to Tenant {message.TenantId}.");
        }

        // The conditional update is the concurrency gate. Only one delivery of this event
        // can transition Pending to Done; competing redeliveries observe the committed state.
        var nowUtc = DateTime.UtcNow;
        var claimed = await db.ActivityDeliveries
            .IgnoreQueryFilters()
            .Where(delivery =>
                delivery.ActivityId == message.ActivityId &&
                delivery.Channel == DeliveryChannel.Notification &&
                delivery.Status == DeliveryStatus.Pending)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.Status, DeliveryStatus.Done)
                .SetProperty(delivery => delivery.AttemptCount, delivery => delivery.AttemptCount + 1)
                .SetProperty(delivery => delivery.LastAttemptAt, nowUtc)
                .SetProperty(delivery => delivery.CompletedAt, nowUtc)
                .SetProperty(delivery => delivery.NextAttemptAt, (DateTime?)null)
                .SetProperty(delivery => delivery.LastError, (string?)null),
                context.CancellationToken);

        if (claimed == 0)
        {
            var currentStatus = await db.ActivityDeliveries
                .IgnoreQueryFilters()
                .Where(delivery =>
                    delivery.ActivityId == message.ActivityId &&
                    delivery.Channel == DeliveryChannel.Notification)
                .Select(delivery => (DeliveryStatus?)delivery.Status)
                .SingleOrDefaultAsync(context.CancellationToken);

            if (currentStatus == DeliveryStatus.Done)
            {
                logger.LogInformation(
                    "Notification for Activity {ActivityId} was already completed; duplicate event {EventId} ignored.",
                    message.ActivityId, message.EventId);
                await transaction.CommitAsync(context.CancellationToken);
                return;
            }

            if (currentStatus is DeliveryStatus.Failed or DeliveryStatus.LegacyUnknown)
            {
                logger.LogWarning(
                    "Notification for Activity {ActivityId} has status {Status}; event {EventId} will not be delivered automatically.",
                    message.ActivityId, currentStatus, message.EventId);
                await transaction.CommitAsync(context.CancellationToken);
                return;
            }

            throw new InvalidOperationException(
                $"Notification Delivery row is missing or not Pending for Activity {message.ActivityId}.");
        }

        var notificationExists = await db.Notifications
            .IgnoreQueryFilters()
            .AnyAsync(notification => notification.ActivityId == message.ActivityId,
                context.CancellationToken);

        if (!notificationExists)
        {
            db.Notifications.Add(new Notification
            {
                ActivityId = message.ActivityId
            });

            await db.SaveChangesAsync(context.CancellationToken);
        }

        await transaction.CommitAsync(context.CancellationToken);

        logger.LogInformation(
            "Notification delivery completed for Activity {ActivityId}, EventId {EventId}.",
            message.ActivityId, message.EventId);
    }
}
