using System.Net;
using System.Net.Sockets;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CRM.Core.Contracts;
using CRM.Core.Enums;
using CRM.Infrastructure;
using CRM.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.Contrib.WaitAndRetry;

namespace CRM.Worker.Webhooks;

public sealed class WebhookDeliveryProcessor(
    CrmDbContext db,
    IHttpClientFactory httpClientFactory,
    IOptions<WebhookDeliveryOptions> options,
    ILogger<WebhookDeliveryProcessor> logger)
{
    private readonly WebhookDeliveryOptions _options = options.Value;

    public async Task ProcessAsync(
        ActivityCreatedV1 message,
        CancellationToken cancellationToken)
    {
        var activityExists = await db.Activities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(activity =>
                activity.Id == message.ActivityId &&
                activity.TenantId == message.TenantId,
                cancellationToken);

        if (!activityExists)
        {
            throw new InvalidOperationException(
                $"Activity {message.ActivityId} does not belong to Tenant {message.TenantId}.");
        }

        var nowUtc = DateTime.UtcNow;
        var leaseToken = Guid.NewGuid();

        // This conditional update serializes the first delivery, retries and RabbitMQ redeliveries.
        // NextAttemptAt prevents an old duplicate broker message from bypassing the persisted delay.
        var claimed = await db.ActivityDeliveries
            .IgnoreQueryFilters()
            .Where(delivery =>
                delivery.ActivityId == message.ActivityId &&
                delivery.Channel == DeliveryChannel.Webhook &&
                delivery.Status == DeliveryStatus.Pending &&
                (delivery.LeaseUntil == null || delivery.LeaseUntil <= nowUtc) &&
                (delivery.NextAttemptAt == null || delivery.NextAttemptAt <= nowUtc))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.AttemptCount, delivery => delivery.AttemptCount + 1)
                .SetProperty(delivery => delivery.LastAttemptAt, nowUtc)
                .SetProperty(delivery => delivery.NextAttemptAt, (DateTime?)null)
                .SetProperty(delivery => delivery.LeaseUntil, nowUtc.AddSeconds(_options.LeaseDurationSeconds))
                .SetProperty(delivery => delivery.LeaseToken, leaseToken),
                cancellationToken);

        if (claimed == 0)
        {
            logger.LogDebug(
                "Webhook delivery for Activity {ActivityId} was already completed, leased or not due. EventId={EventId}",
                message.ActivityId,
                message.EventId);
            return;
        }

        var attemptCount = await db.ActivityDeliveries
            .IgnoreQueryFilters()
            .Where(delivery =>
                delivery.ActivityId == message.ActivityId &&
                delivery.Channel == DeliveryChannel.Webhook &&
                delivery.LeaseToken == leaseToken)
            .Select(delivery => delivery.AttemptCount)
            .SingleAsync(cancellationToken);

        if (attemptCount > _options.MaxAttempts)
        {
            await CompleteAsync(
                message.ActivityId,
                leaseToken,
                DeliveryStatus.Failed,
                null,
                $"Maximum of {_options.MaxAttempts} attempts reached while recovering an interrupted delivery.",
                cancellationToken);

            logger.LogError(
                "Webhook delivery for Activity {ActivityId} exceeded the configured attempt limit during recovery.",
                message.ActivityId);
            return;
        }

        var endpoint = await db.TenantWebhookEndpoints
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.TenantId == message.TenantId, cancellationToken);

        if (endpoint is null || !endpoint.IsEnabled)
        {
            var reason = endpoint is null
                ? "No Webhook endpoint is configured for this Tenant."
                : "The Tenant Webhook endpoint is disabled.";

            await MarkSkippedAsync(message.ActivityId, leaseToken, reason, cancellationToken);

            logger.LogWarning(
                "Webhook delivery skipped for Activity {ActivityId}: endpoint missing or disabled.",
                message.ActivityId);
            return;
        }

        if (!Uri.TryCreate(endpoint.Url, UriKind.Absolute, out var endpointUri) ||
            !WebhookUrlValidator.IsAllowed(endpointUri))
        {
            await CompleteAsync(
                message.ActivityId,
                leaseToken,
                DeliveryStatus.Failed,
                null,
                "The configured Webhook URL must be an absolute HTTP(S) URL without user information or a fragment.",
                cancellationToken);

            logger.LogWarning(
                "Webhook delivery rejected for Activity {ActivityId}: destination URL is invalid.",
                message.ActivityId);
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpointUri)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(message),
                Encoding.UTF8,
                "application/json")
        };

        request.Headers.TryAddWithoutValidation("X-Event-Id", message.EventId.ToString("D"));
        request.Headers.TryAddWithoutValidation("X-Event-Type", "ActivityCreated.v1");
        request.Headers.TryAddWithoutValidation("X-Tenant-Id", message.TenantId.ToString());

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.HttpTimeoutSeconds));


            var client = httpClientFactory.CreateClient("webhooks");
            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);

            if (response.IsSuccessStatusCode)
            {
                await CompleteAsync(
                    message.ActivityId,
                    leaseToken,
                    DeliveryStatus.Done,
                    null,
                    null,
                    cancellationToken);

                logger.LogInformation(
                    "Webhook delivered for Activity {ActivityId}, Tenant {TenantId}, EventId {EventId}, StatusCode={StatusCode}, Attempt={Attempt}.",
                    message.ActivityId,
                    message.TenantId,
                    message.EventId,
                    (int)response.StatusCode,
                    attemptCount);
                return;
            }

            var error = $"Destination returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";
            if (IsTransient(response.StatusCode))
            {
                var retryAfter = GetRetryAfter(response.Headers.RetryAfter);
                await HandleTransientFailureAsync(
                    message.ActivityId,
                    leaseToken,
                    attemptCount,
                    error,
                    retryAfter,
                    cancellationToken);
                return;
            }

            await CompleteAsync(
                message.ActivityId,
                leaseToken,
                DeliveryStatus.Failed,
                null,
                error,
                cancellationToken);

            logger.LogWarning(
                "Webhook permanently failed for Activity {ActivityId}, EventId {EventId}, StatusCode={StatusCode}.",
                message.ActivityId,
                message.EventId,
                (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await HandleTransientFailureAsync(
                message.ActivityId,
                leaseToken,
                attemptCount,
                $"Webhook request timed out after {_options.HttpTimeoutSeconds} seconds.",
                null,
                cancellationToken);
        }
        catch (SocketException exception)
        {
            await HandleTransientFailureAsync(
                message.ActivityId,
                leaseToken,
                attemptCount,
                exception.Message,
                null,
                cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            await HandleTransientFailureAsync(
                message.ActivityId,
                leaseToken,
                attemptCount,
                exception.Message,
                null,
                cancellationToken);
        }
    }

    private Task MarkSkippedAsync(
        long activityId,
        Guid leaseToken,
        string reason,
        CancellationToken cancellationToken) =>
        db.ActivityDeliveries
            .IgnoreQueryFilters()
            .Where(delivery =>
                delivery.ActivityId == activityId &&
                delivery.Channel == DeliveryChannel.Webhook &&
                delivery.Status == DeliveryStatus.Pending &&
                delivery.LeaseToken == leaseToken)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.Status, DeliveryStatus.Skipped)
                .SetProperty(delivery => delivery.AttemptCount, delivery => delivery.AttemptCount - 1)
                .SetProperty(delivery => delivery.NextAttemptAt, (DateTime?)null)
                .SetProperty(delivery => delivery.CompletedAt, DateTime.UtcNow)
                .SetProperty(delivery => delivery.LastError, reason)
                .SetProperty(delivery => delivery.LeaseUntil, (DateTime?)null)
                .SetProperty(delivery => delivery.LeaseToken, (Guid?)null),
                cancellationToken);

    private async Task HandleTransientFailureAsync(
        long activityId,
        Guid leaseToken,
        int attemptCount,
        string error,
        TimeSpan? retryAfter,
        CancellationToken cancellationToken)
    {
        if (attemptCount >= _options.MaxAttempts)
        {
            await CompleteAsync(
                activityId,
                leaseToken,
                DeliveryStatus.Failed,
                null,
                $"Maximum of {_options.MaxAttempts} attempts reached. {error}",
                cancellationToken);

            logger.LogError(
                "Webhook delivery exhausted {MaxAttempts} attempts for Activity {ActivityId}.",
                _options.MaxAttempts,
                activityId);
            return;
        }

        var backoff = Backoff.ExponentialBackoff(
                TimeSpan.FromSeconds(_options.RetryBaseDelaySeconds),
                retryCount: _options.MaxAttempts - 1,
                factor: 2.0)
            .ElementAt(attemptCount - 1);

        var delay = retryAfter is { } serverDelay && serverDelay > backoff
            ? serverDelay
            : backoff;

        var nextAttemptAt = DateTime.UtcNow.Add(delay);

        await CompleteAsync(
            activityId,
            leaseToken,
            DeliveryStatus.Pending,
            nextAttemptAt,
            error,
            cancellationToken);

        logger.LogWarning(
            "Webhook delivery failed transiently for Activity {ActivityId}; attempt {Attempt}/{MaxAttempts}, next attempt at {NextAttemptAtUtc}. Error={Error}",
            activityId,
            attemptCount,
            _options.MaxAttempts,
            nextAttemptAt,
            error);
    }

    private Task CompleteAsync(
        long activityId,
        Guid leaseToken,
        DeliveryStatus status,
        DateTime? nextAttemptAt,
        string? error,
        CancellationToken cancellationToken)
    {
        if (error is { Length: > 2000 })
            error = error[..2000];

        var completedAt = status is DeliveryStatus.Done or DeliveryStatus.Failed
            ? DateTime.UtcNow
            : (DateTime?)null;

        return db.ActivityDeliveries
            .IgnoreQueryFilters()
            .Where(delivery =>
                delivery.ActivityId == activityId &&
                delivery.Channel == DeliveryChannel.Webhook &&
                delivery.Status == DeliveryStatus.Pending &&
                delivery.LeaseToken == leaseToken)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.Status, status)
                .SetProperty(delivery => delivery.NextAttemptAt, nextAttemptAt)
                .SetProperty(delivery => delivery.CompletedAt, completedAt)
                .SetProperty(delivery => delivery.LastError, error)
                .SetProperty(delivery => delivery.LeaseUntil, (DateTime?)null)
                .SetProperty(delivery => delivery.LeaseToken, (Guid?)null),
                cancellationToken);
    }

    private static bool IsTransient(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.RequestTimeout or (HttpStatusCode)429 ||
        (int)statusCode >= 500;

    private static TimeSpan? GetRetryAfter(RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter?.Delta is { } delta)
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;

        if (retryAfter?.Date is { } date)
        {
            var delay = date - DateTimeOffset.UtcNow;
            return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
        }

        return null;
    }
}
