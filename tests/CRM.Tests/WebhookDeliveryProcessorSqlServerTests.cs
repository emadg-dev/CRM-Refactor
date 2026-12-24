using System.Net;
using System.Net.Http.Headers;
using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using CRM.Infrastructure.Tenancy;
using CRM.Worker.Webhooks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
namespace CRM.Tests;

public sealed class WebhookDeliveryProcessorSqlServerTests
{
    [SqlServerTheory]
    [InlineData(HttpStatusCode.OK, DeliveryStatus.Done, 0)]
    [InlineData(HttpStatusCode.BadRequest, DeliveryStatus.Failed, 0)]
    [InlineData(HttpStatusCode.Redirect, DeliveryStatus.Failed, 0)]
    [InlineData(HttpStatusCode.ServiceUnavailable, DeliveryStatus.Pending, 1)]
    [InlineData(HttpStatusCode.RequestTimeout, DeliveryStatus.Pending, 1)]
    [InlineData((HttpStatusCode)429, DeliveryStatus.Pending, 1)]
    public async Task ProcessAsync_ClassifiesHttpResponsesAndPersistsDeliveryState(
        HttpStatusCode responseCode, DeliveryStatus expectedStatus, int expectedScheduledRetry)
    {
        await using var fixture = await SqlFixture.CreateAsync();
        var before = DateTime.UtcNow;
        var handler = new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(responseCode)));
        var processor = fixture.CreateProcessor(handler);

        await processor.ProcessAsync(fixture.Message, CancellationToken.None);

        var delivery = await fixture.ReadDeliveryAsync();
        Assert.Equal(expectedStatus, delivery.Status);
        Assert.Equal(1, delivery.AttemptCount);
        Assert.Null(delivery.LeaseToken);
        Assert.Null(delivery.LeaseUntil);

        if (expectedScheduledRetry == 1)
        {
            Assert.NotNull(delivery.NextAttemptAt);
            Assert.True(delivery.NextAttemptAt >= before.AddMilliseconds(800));
            Assert.Null(delivery.CompletedAt);
        }
        else
        {
            Assert.Null(delivery.NextAttemptAt);
            Assert.NotNull(delivery.CompletedAt);
        }
    }

    [SqlServerTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessAsync_SkipsDeliveryWhenEndpointIsMissingOrDisabled(bool removeEndpoint)
    {
        await using var fixture = await SqlFixture.CreateAsync();
        if (removeEndpoint)
        {
            await fixture.Db.TenantWebhookEndpoints.IgnoreQueryFilters()
                .Where(endpoint => endpoint.TenantId == fixture.TenantId)
                .ExecuteDeleteAsync();
        }
        else
        {
            await fixture.Db.TenantWebhookEndpoints.IgnoreQueryFilters()
                .Where(endpoint => endpoint.TenantId == fixture.TenantId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(endpoint => endpoint.IsEnabled, false));
        }

        var requestCount = 0;
        var handler = new StubHandler((_, _) =>
        {
            requestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        await fixture.CreateProcessor(handler).ProcessAsync(fixture.Message, CancellationToken.None);

        var delivery = await fixture.ReadDeliveryAsync();
        Assert.Equal(DeliveryStatus.Skipped, delivery.Status);
        Assert.Equal(0, delivery.AttemptCount);
        Assert.Equal(0, requestCount);
        Assert.NotNull(delivery.CompletedAt);
        Assert.Null(delivery.NextAttemptAt);
        Assert.Null(delivery.LeaseToken);
        Assert.Null(delivery.LeaseUntil);
        Assert.Contains(removeEndpoint ? "No Webhook endpoint" : "disabled", delivery.LastError,
            StringComparison.OrdinalIgnoreCase);
    }

    [SqlServerFact]
    public async Task ProcessAsync_HonorsLongerRetryAfterHeader()
    {
        await using var fixture = await SqlFixture.CreateAsync();
        var before = DateTime.UtcNow;
        var handler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(4));
            return Task.FromResult(response);
        });

        await fixture.CreateProcessor(handler).ProcessAsync(fixture.Message, CancellationToken.None);

        var delivery = await fixture.ReadDeliveryAsync();
        Assert.Equal(DeliveryStatus.Pending, delivery.Status);
        Assert.NotNull(delivery.NextAttemptAt);
        Assert.True(delivery.NextAttemptAt >= before.AddSeconds(3.5));
    }

    [SqlServerFact]
    public async Task ProcessAsync_TimeoutSchedulesDurableRetry()
    {
        await using var fixture = await SqlFixture.CreateAsync();
        var handler = new StubHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var processor = fixture.CreateProcessor(handler, timeoutSeconds: 1);
        await processor.ProcessAsync(fixture.Message, CancellationToken.None);

        var delivery = await fixture.ReadDeliveryAsync();
        Assert.Equal(DeliveryStatus.Pending, delivery.Status);
        Assert.Equal(1, delivery.AttemptCount);
        Assert.NotNull(delivery.NextAttemptAt);
        Assert.Contains("timed out", delivery.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Null(delivery.LeaseToken);
    }

    [SqlServerFact]
    public async Task ProcessAsync_SendsStableEventAndTenantHeaders()
    {
        await using var fixture = await SqlFixture.CreateAsync();
        HttpRequestMessage? captured = null;
        var handler = new StubHandler((request, _) =>
        {
            captured = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers)
                captured.Headers.TryAddWithoutValidation(header.Key, header.Value);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
        });

        await fixture.CreateProcessor(handler).ProcessAsync(fixture.Message, CancellationToken.None);

        Assert.NotNull(captured);
        Assert.Equal(fixture.Message.EventId.ToString("D"), Assert.Single(captured.Headers.GetValues("X-Event-Id")));
        Assert.Equal("ActivityCreated.v1", Assert.Single(captured.Headers.GetValues("X-Event-Type")));
        Assert.Equal(fixture.TenantId.ToString(), Assert.Single(captured.Headers.GetValues("X-Tenant-Id")));
    }

    private sealed class StubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class TestTenantContext : ITenantContext
    {
        public int? TenantId { get; set; }
    }

    private sealed class SqlFixture : IAsyncDisposable
    {
        private readonly Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction _transaction;

        private SqlFixture(
            CrmDbContext db,
            Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
            int tenantId,
            long contactId,
            long activityId,
            ActivityCreatedV1 message)
        {
            Db = db;
            _transaction = transaction;
            TenantId = tenantId;
            ContactId = contactId;
            ActivityId = activityId;
            Message = message;
        }

        public CrmDbContext Db { get; }
        public int TenantId { get; }
        public long ContactId { get; }
        public long ActivityId { get; }
        public ActivityCreatedV1 Message { get; }

        public static async Task<SqlFixture> CreateAsync()
        {
            var connectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING");
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new InvalidOperationException("CRM_TEST_CONNECTION_STRING is required for SQL Server integration tests.");

            var options = new DbContextOptionsBuilder<CrmDbContext>()
                .UseSqlServer(connectionString)
                .Options;
            var tenantContext = new TestTenantContext();
            var contactId = DateTime.UtcNow.Ticks + Random.Shared.Next(1, 1000);
            var db = new CrmDbContext(options, tenantContext);
            var transaction = await db.Database.BeginTransactionAsync();

            try
            {
                var tenant = new Tenant
                {
                    Name = "Automated Test Tenant",
                    CreatedAt = DateTime.UtcNow
                };
                db.Tenants.Add(tenant);
                await db.SaveChangesAsync();
                var tenantId = tenant.TenantId;
                tenantContext.TenantId = tenantId;

                db.Contacts.Add(new CntContact { Id = contactId, TenantId = tenantId });
                await db.SaveChangesAsync();

                var activity = new CrmActivity
                {
                    TenantId = tenantId,
                    ContactId = contactId,
                    Title = "Webhook processor integration test"
                };
                db.Activities.Add(activity);
                await db.SaveChangesAsync();

                db.ActivityDeliveries.Add(new ActivityDelivery
                {
                    ActivityId = activity.Id,
                    Channel = DeliveryChannel.Webhook,
                    Status = DeliveryStatus.Pending
                });
                db.TenantWebhookEndpoints.Add(new TenantWebhookEndpoint
                {
                    TenantId = tenantId,
                    Url = "https://webhook.test/events",
                    IsEnabled = true
                });
                await db.SaveChangesAsync();

                var message = new ActivityCreatedV1(
                    Guid.NewGuid(), activity.Id, tenantId, contactId,
                    activity.Title, DateTime.UtcNow);

                return new SqlFixture(db, transaction, tenantId, contactId, activity.Id, message);
            }
            catch
            {
                await transaction.RollbackAsync();
                await transaction.DisposeAsync();
                await db.DisposeAsync();
                throw;
            }
        }

        public WebhookDeliveryProcessor CreateProcessor(
            HttpMessageHandler handler, int timeoutSeconds = 5)
        {
            var options = Options.Create(new WebhookDeliveryOptions
            {
                MaxAttempts = 5,
                HttpTimeoutSeconds = timeoutSeconds,
                LeaseDurationSeconds = timeoutSeconds + 10,
                RetryBaseDelaySeconds = 1,
                PollingIntervalSeconds = 1,
                BatchSize = 10
            });

            return new WebhookDeliveryProcessor(
                Db,
                new StubHttpClientFactory(handler),
                options,
                NullLogger<WebhookDeliveryProcessor>.Instance);
        }

        public Task<ActivityDelivery> ReadDeliveryAsync() =>
            Db.ActivityDeliveries.IgnoreQueryFilters().AsNoTracking().SingleAsync(x =>
                x.ActivityId == ActivityId && x.Channel == DeliveryChannel.Webhook);

        public async ValueTask DisposeAsync()
        {
            await _transaction.RollbackAsync();
            await _transaction.DisposeAsync();
            await Db.DisposeAsync();
        }
    }
}

internal sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")))
            Skip = "Set CRM_TEST_CONNECTION_STRING to a migrated, isolated SQL Server test database.";
    }
}

internal sealed class SqlServerTheoryAttribute : TheoryAttribute
{
    public SqlServerTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")))
            Skip = "Set CRM_TEST_CONNECTION_STRING to a migrated, isolated SQL Server test database.";
    }
}
