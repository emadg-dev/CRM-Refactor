using System.Text.Json;
using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Infrastructure;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CRM.Worker.Outbox;

public sealed class OutboxPublisherService(
    IServiceScopeFactory scopeFactory,
    IBus bus,
    IOptions<OutboxPublisherOptions> options,
    ILogger<OutboxPublisherService> logger) : BackgroundService
{
    private readonly OutboxPublisherOptions _options = options.Value;
    private DateTime _nextCleanupUtc = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ValidateOptions();
        logger.LogInformation(
            "Outbox Publisher started. PublishingEnabled={PublishingEnabled}, CleanupEnabled={CleanupEnabled}, BatchSize={BatchSize}, RetentionDays={RetentionDays}",
            _options.PublishingEnabled, _options.CleanupEnabled, _options.BatchSize, _options.RetentionPeriodDays);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_options.PublishingEnabled)
                    await PublishBatchAsync(stoppingToken);

                if (_options.CleanupEnabled && DateTime.UtcNow >= _nextCleanupUtc)
                {
                    await CleanupPublishedMessagesAsync(stoppingToken);
                    _nextCleanupUtc = DateTime.UtcNow.AddMinutes(_options.CleanupIntervalMinutes);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Outbox Publisher iteration failed.");
            }

            await Task.Delay(TimeSpan.FromSeconds(_options.PollingIntervalSeconds), stoppingToken);
        }
    }

    private async Task PublishBatchAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        var leaseToken = Guid.NewGuid();

        var claimed = await db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE TOP ({_options.BatchSize}) dbo.OutboxMessage WITH (UPDLOCK, READPAST, ROWLOCK)
SET LeaseUntil = DATEADD(SECOND, {_options.LeaseDurationSeconds}, SYSUTCDATETIME()),
    LeaseToken = {leaseToken}
WHERE PublishedAt IS NULL
  AND (LeaseUntil IS NULL OR LeaseUntil <= SYSUTCDATETIME());", cancellationToken);

        if (claimed == 0)
            return;

        var messages = await db.OutboxMessages
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(message => message.LeaseToken == leaseToken && message.PublishedAt == null)
            .OrderBy(message => message.Id)
            .ToListAsync(cancellationToken);

        foreach (var message in messages)
            await PublishOneAsync(db, message, leaseToken, cancellationToken);
    }

    private async Task PublishOneAsync(
        CrmDbContext db,
        OutboxMessage outbox,
        Guid leaseToken,
        CancellationToken cancellationToken)
    {
        // A batch is processed sequentially. Renew this row immediately before publishing so
        // messages later in the batch do not get reclaimed after their original lease expires.
        var renewed = await db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE dbo.OutboxMessage
SET LeaseUntil = DATEADD(SECOND, {_options.LeaseDurationSeconds}, SYSUTCDATETIME())
WHERE Id = {outbox.Id}
  AND LeaseToken = {leaseToken}
  AND PublishedAt IS NULL
  AND LeaseUntil > SYSUTCDATETIME();", cancellationToken);

        if (renewed != 1)
        {
            logger.LogWarning("Skipping Outbox {OutboxId} because its lease expired or was claimed by another Publisher.", outbox.Id);
            return;
        }

        var leaseLost = false;
        try
        {
            var message = JsonSerializer.Deserialize<ActivityCreatedV1>(outbox.Payload)
                ?? throw new InvalidOperationException($"Outbox payload {outbox.Id} deserialized to null.");

            // Rows created before EventId was added to the payload still use the authoritative Outbox column.
            if (message.EventId == Guid.Empty)
                message = message with { EventId = outbox.EventId };
            else if (message.EventId != outbox.EventId)
                throw new InvalidOperationException($"EventId mismatch for Outbox row {outbox.Id}.");

            using var publishCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var leaseRenewalTask = KeepLeaseAliveAsync(
                db, outbox.Id, leaseToken, publishCts, () => leaseLost = true);

            try
            {
                await bus.Publish(message, publishCts.Token);
            }
            finally
            {
                publishCts.Cancel();
                await leaseRenewalTask;
            }

            var updated = await db.OutboxMessages
                .IgnoreQueryFilters()
                .Where(row => row.Id == outbox.Id && row.LeaseToken == leaseToken && row.PublishedAt == null)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.PublishedAt, DateTime.UtcNow)
                    .SetProperty(row => row.LeaseUntil, (DateTime?)null)
                    .SetProperty(row => row.LeaseToken, (Guid?)null)
                    .SetProperty(row => row.LastError, (string?)null), cancellationToken);

            if (updated == 1)
                logger.LogInformation("Published Outbox {OutboxId}, EventId {EventId}.", outbox.Id, outbox.EventId);
            else
                logger.LogWarning("Outbox {OutboxId} was published but its lease was lost; duplicate publication is possible.", outbox.Id);
        }
        catch (OperationCanceledException) when (leaseLost && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Stopping publication of Outbox {OutboxId} because its lease was lost.", outbox.Id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var retryAt = DateTime.UtcNow.AddSeconds(_options.FailureRetryDelaySeconds);
            var error = exception.ToString();
            if (error.Length > 2000)
                error = error[..2000];

            await db.OutboxMessages
                .IgnoreQueryFilters()
                .Where(row => row.Id == outbox.Id && row.LeaseToken == leaseToken && row.PublishedAt == null)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.AttemptCount, row => row.AttemptCount + 1)
                    .SetProperty(row => row.LastError, error)
                    .SetProperty(row => row.LeaseUntil, retryAt)
                    .SetProperty(row => row.LeaseToken, (Guid?)null), cancellationToken);

            logger.LogError(exception, "Failed to publish Outbox {OutboxId}; retry scheduled at {RetryAtUtc}.", outbox.Id, retryAt);
        }
    }

    private async Task KeepLeaseAliveAsync(
        CrmDbContext db,
        long outboxId,
        Guid leaseToken,
        CancellationTokenSource publishCts,
        Action onLeaseLost)
    {
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(Math.Max(1, _options.LeaseDurationSeconds / 3)));

        try
        {
            while (await timer.WaitForNextTickAsync(publishCts.Token))
            {
                var renewed = await db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE dbo.OutboxMessage
SET LeaseUntil = DATEADD(SECOND, {_options.LeaseDurationSeconds}, SYSUTCDATETIME())
WHERE Id = {outboxId}
  AND LeaseToken = {leaseToken}
  AND PublishedAt IS NULL
  AND LeaseUntil > SYSUTCDATETIME();", publishCts.Token);

                if (renewed == 1)
                    continue;

                onLeaseLost();
                logger.LogWarning("Lease renewal failed for Outbox {OutboxId}; cancelling its publish operation.", outboxId);
                publishCts.Cancel();
                return;
            }
        }
        catch (OperationCanceledException) when (publishCts.IsCancellationRequested)
        {
            // Normal completion or host shutdown.
        }
        catch
        {
            onLeaseLost();
            publishCts.Cancel();
            throw;
        }
    }

    private async Task CleanupPublishedMessagesAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        var cutoffUtc = DateTime.UtcNow.AddDays(-_options.RetentionPeriodDays);

        var deleted = await db.OutboxMessages
            .IgnoreQueryFilters()
            .Where(message => message.PublishedAt != null && message.PublishedAt < cutoffUtc &&
                !db.ActivityDeliveries.IgnoreQueryFilters().Any(delivery =>
                    delivery.ActivityId == message.ActivityId &&
                    (delivery.Status == CRM.Core.Enums.DeliveryStatus.Pending ||
                     delivery.Status == CRM.Core.Enums.DeliveryStatus.Failed)))
            .OrderBy(message => message.Id)
            .Take(_options.BatchSize)
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted > 0)
            logger.LogInformation("Outbox retention removed {DeletedCount} confirmed messages older than {CutoffUtc}.", deleted, cutoffUtc);
    }

    private void ValidateOptions()
    {
        if (_options.BatchSize is < 1 or > 1000)
            throw new InvalidOperationException("Outbox:BatchSize must be between 1 and 1000.");
        if (_options.PollingIntervalSeconds < 1)
            throw new InvalidOperationException("Outbox:PollingIntervalSeconds must be positive.");
        if (_options.LeaseDurationSeconds < 5)
            throw new InvalidOperationException("Outbox:LeaseDurationSeconds must be at least 5.");
        if (_options.FailureRetryDelaySeconds < 1)
            throw new InvalidOperationException("Outbox:FailureRetryDelaySeconds must be positive.");
        if (_options.RetentionPeriodDays < 1)
            throw new InvalidOperationException("Outbox:RetentionPeriodDays must be positive.");
        if (_options.CleanupIntervalMinutes < 1)
            throw new InvalidOperationException("Outbox:CleanupIntervalMinutes must be positive.");
    }
}
