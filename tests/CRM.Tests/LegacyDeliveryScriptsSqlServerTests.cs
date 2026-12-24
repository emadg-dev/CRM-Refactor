using System.Text.Json;
using CRM.Core.Contracts;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace CRM.Tests;

public sealed class LegacyDeliveryScriptsSqlServerTests
{
    [SqlServerFact]
    public async Task DevSeedScript_IsIdempotentAndCreatesContactForTheDevelopmentTenant()
    {
        await using var database = await TemporaryDatabase.CreateAsync();

        await database.ExecuteDevSeedAsync();
        await database.ExecuteDevSeedAsync();

        await using var verify = database.CreateContext();
        var tenant = await verify.Tenants.IgnoreQueryFilters()
            .SingleAsync(item => item.Name == "Development Tenant");
        var contacts = await verify.Contacts.IgnoreQueryFilters()
            .Where(contact => contact.TenantId == tenant.TenantId)
            .ToListAsync();

        Assert.Single(contacts);
        Assert.True(contacts[0].Id > 0);
    }
    [SqlServerFact]
    public async Task BackfillAndResolveScripts_AreResumableIdempotentAndRequireExplicitReview()
    {
        await using var database = await TemporaryDatabase.CreateAsync();

        var tenant = new Tenant { Name = "Legacy script integration test", CreatedAt = DateTime.UtcNow };
        var contactId = DateTime.UtcNow.Ticks + Random.Shared.Next(1, 1000);
        long firstActivityId;
        long secondActivityId;

        await using (var seed = database.CreateContext())
        {
            seed.Tenants.Add(tenant);
            await seed.SaveChangesAsync();

            seed.Contacts.Add(new CntContact { Id = contactId, TenantId = tenant.TenantId });
            await seed.SaveChangesAsync();

            var first = new CrmActivity
            {
                TenantId = tenant.TenantId,
                ContactId = contactId,
                Title = "Legacy activity with notification already attempted",
                NotificationCreated = true,
                WebhookSent = false
            };
            var second = new CrmActivity
            {
                TenantId = tenant.TenantId,
                ContactId = contactId,
                Title = "Legacy activity with webhook already sent",
                NotificationCreated = false,
                WebhookSent = true
            };

            seed.Activities.AddRange(first, second);
            await seed.SaveChangesAsync();
            firstActivityId = first.Id;
            secondActivityId = second.Id;

            seed.ActivityDeliveries.AddRange(
                new ActivityDelivery
                {
                    ActivityId = firstActivityId,
                    Channel = DeliveryChannel.Notification,
                    Status = DeliveryStatus.Failed,
                    AttemptCount = 2,
                    LastError = "Preserve the pre-existing failed state."
                },
                new ActivityDelivery
                {
                    ActivityId = secondActivityId,
                    Channel = DeliveryChannel.Webhook,
                    Status = DeliveryStatus.Done,
                    CompletedAt = DateTime.UtcNow
                });

            seed.OutboxMessages.AddRange(
                CreateOutbox(first, contactId),
                CreateOutbox(second, contactId));
            await seed.SaveChangesAsync();
        }

        var firstRunId = Guid.NewGuid();
        await database.ExecuteBackfillAsync(firstRunId);

        await using (var verify = database.CreateContext())
        {
            var firstDeliveries = await verify.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => x.ActivityId == firstActivityId).ToDictionaryAsync(x => x.Channel);
            Assert.Equal(DeliveryStatus.Failed, firstDeliveries[DeliveryChannel.Notification].Status);
            Assert.Equal(2, firstDeliveries[DeliveryChannel.Notification].AttemptCount);
            Assert.Equal(DeliveryStatus.LegacyUnknown, firstDeliveries[DeliveryChannel.Webhook].Status);

            var secondDeliveries = await verify.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => x.ActivityId == secondActivityId).ToDictionaryAsync(x => x.Channel);
            Assert.Equal(DeliveryStatus.LegacyUnknown, secondDeliveries[DeliveryChannel.Notification].Status);
            Assert.Equal(DeliveryStatus.Done, secondDeliveries[DeliveryChannel.Webhook].Status);

            var checkpoint = await verify.Database.SqlQuery<BackfillCheckpoint>(
                $"SELECT RunId, LastActivityId, ProcessedActivityCount, CompletedAt FROM dbo.ActivityDeliveryBackfillCheckpoint WHERE RunId = {firstRunId}")
                .SingleAsync();
            Assert.Equal(2, checkpoint.ProcessedActivityCount);
            Assert.NotNull(checkpoint.CompletedAt);
        }

        // Re-running a completed RunId does not reinsert deliveries or overwrite known states.
        await database.ExecuteBackfillAsync(firstRunId);
        await using (var verify = database.CreateContext())
        {
            Assert.Equal(4, await verify.ActivityDeliveries.IgnoreQueryFilters()
                .CountAsync(x => x.ActivityId == firstActivityId || x.ActivityId == secondActivityId));
            Assert.Equal(DeliveryStatus.Failed, await verify.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => x.ActivityId == firstActivityId && x.Channel == DeliveryChannel.Notification)
                .Select(x => x.Status).SingleAsync());
        }

        await using (var updateLegacyFlags = database.CreateContext())
        {
            var legacyActivity = await updateLegacyFlags.Activities.IgnoreQueryFilters()
                .SingleAsync(x => x.Id == firstActivityId);
            legacyActivity.WebhookSent = true;
            await updateLegacyFlags.SaveChangesAsync();
        }

        // Reconciliation runs even when the checkpoint for this RunId is already complete.
        await database.ExecuteBackfillAsync(firstRunId);
        await using (var verify = database.CreateContext())
        {
            Assert.Equal(DeliveryStatus.Done, await verify.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => x.ActivityId == firstActivityId && x.Channel == DeliveryChannel.Webhook)
                .Select(x => x.Status).SingleAsync());
            Assert.Equal(DeliveryStatus.LegacyUnknown, await verify.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => x.ActivityId == secondActivityId && x.Channel == DeliveryChannel.Notification)
                .Select(x => x.Status).SingleAsync());
            Assert.Equal(DeliveryStatus.Failed, await verify.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => x.ActivityId == firstActivityId && x.Channel == DeliveryChannel.Notification)
                .Select(x => x.Status).SingleAsync());
        }
        long thirdActivityId;
        await using (var seed = database.CreateContext())
        {
            var third = new CrmActivity
            {
                TenantId = tenant.TenantId,
                ContactId = contactId,
                Title = "Activity added after the first completed backfill",
                NotificationCreated = false,
                WebhookSent = false
            };
            seed.Activities.Add(third);
            await seed.SaveChangesAsync();
            thirdActivityId = third.Id;
        }

        // A new RunId performs final reconciliation and picks up rows added after the previous run.
        var reconciliationRunId = Guid.NewGuid();
        await database.ExecuteBackfillAsync(reconciliationRunId);

        await using (var verify = database.CreateContext())
        {
            Assert.Equal(2, await verify.ActivityDeliveries.IgnoreQueryFilters()
                .CountAsync(x => x.ActivityId == thirdActivityId));
            Assert.All(await verify.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => x.ActivityId == thirdActivityId).ToListAsync(),
                delivery => Assert.Equal(DeliveryStatus.LegacyUnknown, delivery.Status));

            var checkpoint = await verify.Database.SqlQuery<BackfillCheckpoint>(
                $"SELECT RunId, LastActivityId, ProcessedActivityCount, CompletedAt FROM dbo.ActivityDeliveryBackfillCheckpoint WHERE RunId = {reconciliationRunId}")
                .SingleAsync();
            Assert.Equal(3, checkpoint.ProcessedActivityCount);
            Assert.NotNull(checkpoint.CompletedAt);
        }

        var originalSecondEventId = await database.ReadOutboxEventIdAsync(secondActivityId);
        await database.ExecuteResolveAsync(
            (thirdActivityId, (int)DeliveryChannel.Notification, "MarkDone",
                "Confirmed by the historical notification delivery audit record."),
            (secondActivityId, (int)DeliveryChannel.Notification, "Resend",
                "Customer confirmed no notification was received; resend approved."));

        await using (var verify = database.CreateContext())
        {
            Assert.Equal(DeliveryStatus.Done, await verify.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => x.ActivityId == firstActivityId && x.Channel == DeliveryChannel.Webhook)
                .Select(x => x.Status).SingleAsync());
            Assert.Equal(DeliveryStatus.Failed, await verify.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => x.ActivityId == firstActivityId && x.Channel == DeliveryChannel.Notification)
                .Select(x => x.Status).SingleAsync());

            Assert.Equal(DeliveryStatus.Done, await verify.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => x.ActivityId == thirdActivityId && x.Channel == DeliveryChannel.Notification)
                .Select(x => x.Status).SingleAsync());

            var resent = await verify.ActivityDeliveries.IgnoreQueryFilters()
                .SingleAsync(x => x.ActivityId == secondActivityId && x.Channel == DeliveryChannel.Notification);
            Assert.Equal(DeliveryStatus.Pending, resent.Status);
            Assert.Equal(0, resent.AttemptCount);
            Assert.NotNull(resent.NextAttemptAt);
            Assert.Null(resent.LeaseToken);

            var newEventId = await verify.OutboxMessages.IgnoreQueryFilters()
                .Where(x => x.ActivityId == secondActivityId)
                .Select(x => x.EventId).SingleAsync();
            Assert.NotEqual(originalSecondEventId, newEventId);

            var audit = await verify.Database.SqlQuery<ReplayAudit>(
                $"SELECT ActivityId, Channel, Action, PreviousStatus, NewEventId FROM dbo.ActivityDeliveryReplayAudit ORDER BY ReplayAuditId")
                .ToListAsync();
            Assert.Equal(2, audit.Count);
            Assert.Contains(audit, x => x.ActivityId == thirdActivityId && x.Channel == (int)DeliveryChannel.Notification && x.Action == "MarkDone" && x.NewEventId == null);
            Assert.Contains(audit, x => x.ActivityId == secondActivityId && x.Action == "Resend" && x.NewEventId == newEventId);
        }

        // A Resend is rejected while the other delivery channel is Pending.
        await using (var mutate = database.CreateContext())
        {
            var otherChannel = await mutate.ActivityDeliveries.IgnoreQueryFilters()
                .SingleAsync(x => x.ActivityId == thirdActivityId && x.Channel == DeliveryChannel.Notification);
            otherChannel.Status = DeliveryStatus.Pending;
            await mutate.SaveChangesAsync();
        }

        var exception = await Assert.ThrowsAsync<SqlException>(() =>
            database.ExecuteResolveAsync(
                (thirdActivityId, (int)DeliveryChannel.Webhook, "Resend",
                    "Reviewed request to resend webhook after checking history.")));
        Assert.Equal(51105, exception.Number);

        await using (var verify = database.CreateContext())
        {
            Assert.Equal(DeliveryStatus.LegacyUnknown, await verify.ActivityDeliveries.IgnoreQueryFilters()
                .Where(x => x.ActivityId == thirdActivityId && x.Channel == DeliveryChannel.Webhook)
                .Select(x => x.Status).SingleAsync());
            Assert.Equal(2, await verify.Database.SqlQueryRaw<int>(
                "SELECT COUNT(*) AS [Value] FROM dbo.ActivityDeliveryReplayAudit")
                .SingleAsync());
        }

        var emptyReview = await Assert.ThrowsAsync<SqlException>(() =>
            database.ExecuteResolveAsync());
        Assert.Equal(51100, emptyReview.Number);
    }

    private static OutboxMessage CreateOutbox(CrmActivity activity, long contactId)
    {
        var eventId = Guid.NewGuid();
        return new OutboxMessage
        {
            EventId = eventId,
            ActivityId = activity.Id,
            EventType = "ActivityCreated.v1",
            Payload = JsonSerializer.Serialize(new ActivityCreatedV1(
                eventId, activity.Id, activity.TenantId, contactId, activity.Title, DateTime.UtcNow))
        };
    }

    private sealed class TemporaryDatabase : IAsyncDisposable
    {
        private readonly string _databaseConnectionString;
        private readonly string _masterConnectionString;

        private TemporaryDatabase(string databaseConnectionString, string masterConnectionString)
        {
            _databaseConnectionString = databaseConnectionString;
            _masterConnectionString = masterConnectionString;
        }

        public CrmDbContext CreateContext() => new(
            new DbContextOptionsBuilder<CrmDbContext>()
                .UseSqlServer(_databaseConnectionString)
                .Options);

        public static async Task<TemporaryDatabase> CreateAsync()
        {
            var baseConnectionString = Environment.GetEnvironmentVariable("CRM_TEST_CONNECTION_STRING")
                ?? throw new InvalidOperationException("CRM_TEST_CONNECTION_STRING is required.");
            var databaseName = "CrmLegacyScripts_" + Guid.NewGuid().ToString("N");
            var master = new SqlConnectionStringBuilder(baseConnectionString) { InitialCatalog = "master" };
            var database = new SqlConnectionStringBuilder(baseConnectionString) { InitialCatalog = databaseName };

            await using (var connection = new SqlConnection(master.ConnectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = $"CREATE DATABASE [{databaseName}]";
                await command.ExecuteNonQueryAsync();
            }

            var fixture = new TemporaryDatabase(database.ConnectionString, master.ConnectionString);
            try
            {
                await using var context = fixture.CreateContext();
                await context.Database.MigrateAsync();
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public async Task ExecuteDevSeedAsync()
        {
            var script = await File.ReadAllTextAsync(Path.Combine(
                AppContext.BaseDirectory, "Scripts", "dev-seed.sql"));
            await ExecuteSqlAsync(script);
        }
        public async Task ExecuteBackfillAsync(Guid runId)
        {
            var script = await File.ReadAllTextAsync(Path.Combine(
                AppContext.BaseDirectory, "Scripts", "BackfillActivityDeliveries.sql"));
            script = script
                .Replace("DECLARE @ApplyChanges bit = 0;", "DECLARE @ApplyChanges bit = 1;", StringComparison.Ordinal)
                .Replace("DECLARE @BatchSize int = 500;", "DECLARE @BatchSize int = 1;", StringComparison.Ordinal)
                .Replace("DECLARE @RunId uniqueidentifier = 'B7D9D9F0-75C4-4B12-A7CF-7EDE9F41D811';",
                    $"DECLARE @RunId uniqueidentifier = '{runId:D}';", StringComparison.Ordinal);
            await ExecuteSqlAsync(script);
        }

        public async Task ExecuteResolveAsync(params (long ActivityId, int Channel, string Action, string Reason)[] reviewed)
        {
            var script = await File.ReadAllTextAsync(Path.Combine(
                AppContext.BaseDirectory, "Scripts", "ResolveLegacyActivityDeliveries.sql"));

            if (reviewed.Length > 0)
            {
                var values = string.Join(",\n", reviewed.Select(x =>
                    $"({x.ActivityId}, {x.Channel}, '{x.Action}', N'{x.Reason.Replace("'", "''", StringComparison.Ordinal)}')"));
                script = script.Replace(
                    "*/\n\nIF NOT EXISTS (SELECT 1 FROM @Reviewed)",
                    $"*/\nINSERT @Reviewed (ActivityId, Channel, Action, Reason) VALUES\n{values};\n\nIF NOT EXISTS (SELECT 1 FROM @Reviewed)",
                    StringComparison.Ordinal);
            }

            await ExecuteSqlAsync(script);
        }

        public async Task<Guid> ReadOutboxEventIdAsync(long activityId)
        {
            await using var context = CreateContext();
            return await context.OutboxMessages.IgnoreQueryFilters()
                .Where(x => x.ActivityId == activityId).Select(x => x.EventId).SingleAsync();
        }

        private async Task ExecuteSqlAsync(string sql)
        {
            await using var connection = new SqlConnection(_databaseConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 120;
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = new SqlConnection(_masterConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandTimeout = 30;
            command.CommandText = "ALTER DATABASE [" +
                new SqlConnectionStringBuilder(_databaseConnectionString).InitialCatalog +
                "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" +
                new SqlConnectionStringBuilder(_databaseConnectionString).InitialCatalog + "];";
            await command.ExecuteNonQueryAsync();
        }
    }

    private sealed class BackfillCheckpoint
    {
        public Guid RunId { get; set; }
        public long LastActivityId { get; set; }
        public long ProcessedActivityCount { get; set; }
        public DateTime? CompletedAt { get; set; }
    }

    private sealed class ReplayAudit
    {
        public long ActivityId { get; set; }
        public int Channel { get; set; }
        public string Action { get; set; } = string.Empty;
        public int PreviousStatus { get; set; }
        public Guid? NewEventId { get; set; }
    }
}
