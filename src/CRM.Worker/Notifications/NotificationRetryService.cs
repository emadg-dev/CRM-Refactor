using System.Text.Json;
using CRM.Core.Contracts;
using CRM.Core.Enums;
using CRM.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CRM.Worker.Notifications;

public sealed class NotificationRetryService(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationRetryOptions> options,
    ILogger<NotificationRetryService> logger) : BackgroundService
{
    private readonly NotificationRetryOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ValidateOptions();
        logger.LogInformation(
            "Notification retry scheduler started. PollingIntervalSeconds={PollingIntervalSeconds}, BatchSize={BatchSize}.",
            _options.PollingIntervalSeconds,
            _options.BatchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessDueDeliveriesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Notification retry scheduler iteration failed.");
            }

            await Task.Delay(TimeSpan.FromSeconds(_options.PollingIntervalSeconds), stoppingToken);
        }
    }

    private async Task ProcessDueDeliveriesAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        var processor = scope.ServiceProvider.GetRequiredService<NotificationDeliveryProcessor>();
        var nowUtc = DateTime.UtcNow;

        // A published Outbox event is the durable recovery source when RabbitMQ has moved
        // the original notification message to its error queue before delivery completion.
        var activityIds = await db.ActivityDeliveries
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(delivery =>
                delivery.Channel == DeliveryChannel.Notification &&
                delivery.Status == DeliveryStatus.Pending &&
                (delivery.LeaseUntil == null || delivery.LeaseUntil <= nowUtc) &&
                (
                    (delivery.NextAttemptAt != null && delivery.NextAttemptAt <= nowUtc) ||
                    (delivery.NextAttemptAt == null &&
                     (delivery.AttemptCount > 0 ||
                      db.OutboxMessages.IgnoreQueryFilters().Any(message =>
                          message.ActivityId == delivery.ActivityId &&
                          message.EventType == "ActivityCreated.v1" &&
                          message.PublishedAt != null)))
                ))
            .OrderBy(delivery => delivery.NextAttemptAt)
            .ThenBy(delivery => delivery.ActivityId)
            .Take(_options.BatchSize)
            .Select(delivery => delivery.ActivityId)
            .ToListAsync(cancellationToken);

        foreach (var activityId in activityIds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var outbox = await db.OutboxMessages
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(message => message.ActivityId == activityId &&
                                  message.EventType == "ActivityCreated.v1")
                .Select(message => new { message.Payload, message.EventId })
                .SingleOrDefaultAsync(cancellationToken);

            if (outbox is null)
            {
                await MarkDeliveryFailedAsync(db, activityId,
                    "The original ActivityCreated event payload is missing from the Outbox.", cancellationToken);
                logger.LogError(
                    "Cannot retry Notification for Activity {ActivityId}: original Outbox payload is missing.",
                    activityId);
                continue;
            }

            ActivityCreatedV1? message;
            try
            {
                message = JsonSerializer.Deserialize<ActivityCreatedV1>(outbox.Payload);
            }
            catch (JsonException exception)
            {
                await MarkDeliveryFailedAsync(db, activityId,
                    $"The original Outbox payload is invalid JSON: {exception.Message}", cancellationToken);
                logger.LogError(exception,
                    "Cannot retry Notification for Activity {ActivityId}: original Outbox payload is invalid.",
                    activityId);
                continue;
            }

            if (message is null)
            {
                await MarkDeliveryFailedAsync(db, activityId,
                    "The original ActivityCreated event payload deserialized to null.", cancellationToken);
                continue;
            }

            if (message.EventId == Guid.Empty)
                message = message with { EventId = outbox.EventId };
            else if (message.EventId != outbox.EventId)
            {
                await MarkDeliveryFailedAsync(db, activityId,
                    "The EventId in the Outbox payload does not match the authoritative Outbox EventId.", cancellationToken);
                logger.LogError(
                    "Cannot retry Notification for Activity {ActivityId}: Outbox EventId mismatch.",
                    activityId);
                continue;
            }

            var activityTenantId = await db.Activities
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(activity => activity.Id == activityId)
                .Select(activity => (int?)activity.TenantId)
                .SingleOrDefaultAsync(cancellationToken);

            if (message.ActivityId != activityId || activityTenantId != message.TenantId)
            {
                await MarkDeliveryFailedAsync(db, activityId,
                    "The ActivityId or TenantId in the Outbox payload does not match the persisted Activity.",
                    cancellationToken);
                logger.LogError(
                    "Cannot retry Notification for Activity {ActivityId}: ActivityId or TenantId mismatch in Outbox payload.",
                    activityId);
                continue;
            }

            try
            {
                await processor.ProcessAsync(message, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // Leave the delivery Pending. A database outage or transient insert failure
                // must not turn a recoverable notification into a terminal Failed state.
                logger.LogError(exception,
                    "Notification retry processing failed for Activity {ActivityId}; it will be reconsidered on the next poll.",
                    activityId);
            }
        }
    }

    private static Task MarkDeliveryFailedAsync(
        CrmDbContext db,
        long activityId,
        string reason,
        CancellationToken cancellationToken)
    {
        if (reason.Length > 2000)
            reason = reason[..2000];

        var nowUtc = DateTime.UtcNow;
        return db.ActivityDeliveries
            .IgnoreQueryFilters()
            .Where(delivery =>
                delivery.ActivityId == activityId &&
                delivery.Channel == DeliveryChannel.Notification &&
                delivery.Status == DeliveryStatus.Pending &&
                (delivery.LeaseUntil == null || delivery.LeaseUntil <= nowUtc))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.Status, DeliveryStatus.Failed)
                .SetProperty(delivery => delivery.NextAttemptAt, (DateTime?)null)
                .SetProperty(delivery => delivery.CompletedAt, nowUtc)
                .SetProperty(delivery => delivery.LastError, reason)
                .SetProperty(delivery => delivery.LeaseUntil, (DateTime?)null)
                .SetProperty(delivery => delivery.LeaseToken, (Guid?)null),
                cancellationToken);
    }

    private void ValidateOptions()
    {
        if (_options.PollingIntervalSeconds is < 1 or > 300)
            throw new InvalidOperationException("NotificationRetry:PollingIntervalSeconds must be between 1 and 300.");
        if (_options.BatchSize is < 1 or > 1000)
            throw new InvalidOperationException("NotificationRetry:BatchSize must be between 1 and 1000.");
    }
}