using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CRM.Worker.Notifications;

public sealed class NotificationDeliveryProcessor(
    CrmDbContext db,
    ILogger<NotificationDeliveryProcessor> logger)
{
    public async Task ProcessAsync(ActivityCreatedV1 message, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var activityTenantId = await db.Activities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(activity => activity.Id == message.ActivityId)
            .Select(activity => (int?)activity.TenantId)
            .SingleOrDefaultAsync(cancellationToken);

        if (activityTenantId != message.TenantId)
        {
            throw new InvalidOperationException(
                $"Activity {message.ActivityId} does not belong to Tenant {message.TenantId}.");
        }

        // The conditional update is the concurrency gate for broker redelivery and DB recovery.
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
                .SetProperty(delivery => delivery.LastError, (string?)null)
                .SetProperty(delivery => delivery.LeaseUntil, (DateTime?)null)
                .SetProperty(delivery => delivery.LeaseToken, (Guid?)null),
                cancellationToken);

        if (claimed == 0)
        {
            var currentStatus = await db.ActivityDeliveries
                .IgnoreQueryFilters()
                .Where(delivery =>
                    delivery.ActivityId == message.ActivityId &&
                    delivery.Channel == DeliveryChannel.Notification)
                .Select(delivery => (DeliveryStatus?)delivery.Status)
                .SingleOrDefaultAsync(cancellationToken);

            if (currentStatus is DeliveryStatus.Done or DeliveryStatus.Failed or
                DeliveryStatus.LegacyUnknown or DeliveryStatus.Skipped)
            {
                logger.LogInformation(
                    "Notification delivery for Activity {ActivityId} is already terminal with status {Status}; EventId {EventId} ignored.",
                    message.ActivityId, currentStatus, message.EventId);
                await transaction.CommitAsync(cancellationToken);
                return;
            }

            throw new InvalidOperationException(
                $"Notification Delivery row is missing or not Pending for Activity {message.ActivityId}.");
        }

        var notificationExists = await db.Notifications
            .IgnoreQueryFilters()
            .AnyAsync(notification => notification.ActivityId == message.ActivityId, cancellationToken);

        if (!notificationExists)
        {
            db.Notifications.Add(new Notification { ActivityId = message.ActivityId });
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Notification delivery completed for Activity {ActivityId}, EventId {EventId}.",
            message.ActivityId, message.EventId);
    }
}