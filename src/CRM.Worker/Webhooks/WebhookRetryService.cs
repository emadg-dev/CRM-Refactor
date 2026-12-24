using System.Text.Json;
using CRM.Core.Contracts;
using CRM.Core.Enums;
using CRM.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CRM.Worker.Webhooks;

public sealed class WebhookRetryService(
    IServiceScopeFactory scopeFactory,
    IOptions<WebhookDeliveryOptions> options,
    ILogger<WebhookRetryService> logger) : BackgroundService
{
    private readonly WebhookDeliveryOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ValidateOptions();

        logger.LogInformation(
            "Webhook retry scheduler started. PollingIntervalSeconds={PollingIntervalSeconds}, BatchSize={BatchSize}, MaxAttempts={MaxAttempts}.",
            _options.PollingIntervalSeconds,
            _options.BatchSize,
            _options.MaxAttempts);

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
                logger.LogError(exception, "Webhook retry scheduler iteration failed.");
            }

            await Task.Delay(
                TimeSpan.FromSeconds(_options.PollingIntervalSeconds),
                stoppingToken);
        }
    }

    private async Task ProcessDueDeliveriesAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        var processor = scope.ServiceProvider.GetRequiredService<WebhookDeliveryProcessor>();
        var nowUtc = DateTime.UtcNow;

        // NextAttemptAt is the durable schedule. Published events with no prior attempt
        // are also a safety net for messages moved to the broker error queue before a DB claim.
        // A null value after a prior attempt represents a Worker crash; an expired lease recovers it.
        var activityIds = await db.ActivityDeliveries
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(delivery =>
                delivery.Channel == DeliveryChannel.Webhook &&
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
                await MarkDeliveryFailedAsync(
                    db,
                    activityId,
                    "The original ActivityCreated event payload is missing from the Outbox.",
                    cancellationToken);

                logger.LogError(
                    "Cannot retry Webhook for Activity {ActivityId}: original Outbox payload is missing.",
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
                await MarkDeliveryFailedAsync(
                    db,
                    activityId,
                    $"The original Outbox payload is invalid JSON: {exception.Message}",
                    cancellationToken);

                logger.LogError(
                    exception,
                    "Cannot retry Webhook for Activity {ActivityId}: original Outbox payload is invalid.",
                    activityId);
                continue;
            }

            if (message is null)
            {
                await MarkDeliveryFailedAsync(
                    db,
                    activityId,
                    "The original ActivityCreated event payload deserialized to null.",
                    cancellationToken);
                continue;
            }

            if (message.EventId == Guid.Empty)
                message = message with { EventId = outbox.EventId };
            else if (message.EventId != outbox.EventId)
            {
                await MarkDeliveryFailedAsync(
                    db,
                    activityId,
                    "The EventId in the Outbox payload does not match the authoritative Outbox EventId.",
                    cancellationToken);

                logger.LogError(
                    "Cannot retry Webhook for Activity {ActivityId}: Outbox EventId mismatch.",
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
                await MarkDeliveryFailedAsync(
                    db,
                    activityId,
                    "The ActivityId or TenantId in the Outbox payload does not match the persisted Activity.",
                    cancellationToken);

                logger.LogError(
                    "Cannot retry Webhook for Activity {ActivityId}: ActivityId or TenantId mismatch in Outbox payload.",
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
                // Leave the delivery pending. If a lease was acquired, it expires and this
                // scheduler can recover it; if not, the published Outbox row remains a fallback.
                logger.LogError(
                    exception,
                    "Webhook retry processing failed for Activity {ActivityId}; it will be reconsidered after lease recovery.",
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
                delivery.Channel == DeliveryChannel.Webhook &&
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
        if (_options.MaxAttempts is < 1 or > 20)
            throw new InvalidOperationException("WebhookDelivery:MaxAttempts must be between 1 and 20.");
        if (_options.HttpTimeoutSeconds < 1)
            throw new InvalidOperationException("WebhookDelivery:HttpTimeoutSeconds must be positive.");
        if (_options.LeaseDurationSeconds < _options.HttpTimeoutSeconds + 5)
            throw new InvalidOperationException(
                "WebhookDelivery:LeaseDurationSeconds must exceed HttpTimeoutSeconds by at least five seconds.");
        if (_options.RetryBaseDelaySeconds < 1)
            throw new InvalidOperationException("WebhookDelivery:RetryBaseDelaySeconds must be positive.");
        if (_options.PollingIntervalSeconds < 1)
            throw new InvalidOperationException("WebhookDelivery:PollingIntervalSeconds must be positive.");
        if (_options.BatchSize is < 1 or > 1000)
            throw new InvalidOperationException("WebhookDelivery:BatchSize must be between 1 and 1000.");
    }
}
