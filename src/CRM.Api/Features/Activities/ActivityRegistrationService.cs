using System.Text.Json;
using CRM.Core.Entities;
using CRM.Core.Enums;
using CRM.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using CRM.Infrastructure.Tenancy;

namespace CRM.Api.Features.Activities;

public sealed class ActivityRegistrationService(
    CrmDbContext dbContext,
    ITenantContext tenantContext)
{
    private const string ActivityCreatedEventType = "ActivityCreated.v1";

    public async Task<ActivityRegistrationResult> RegisterAsync(
        long contactId,
        string title,
        string requestKey,
        CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId
            ?? throw new InvalidOperationException("Activity registration requires a resolved Tenant context.");

        var requestHash = ActivityRequestCanonicalizer.ComputeHash(tenantId, contactId, title);

        var existing = await FindByRequestKeyAsync(requestKey, cancellationToken);

        if (existing is not null)
        {
            return ResolveExisting(existing, requestHash);
        }

        await using var transaction =
            await dbContext.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var contactExists = await dbContext.Contacts
                .AsNoTracking()
                .AnyAsync(contact => contact.Id == contactId, cancellationToken);

            if (!contactExists)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new ActivityRegistrationResult(
                    ActivityRegistrationStatus.ContactNotFound, null);
            }

            var activity = new CrmActivity
            {
                TenantId = tenantId,
                ContactId = contactId,
                Title = title,
                RequestKey = requestKey,
                RequestHash = requestHash
            };

            dbContext.Activities.Add(activity);
            await dbContext.SaveChangesAsync(cancellationToken);

            var updatedContacts = await dbContext.Contacts
                .Where(contact => contact.Id == contactId)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(
                        contact => contact.LastActivityAt,
                        contact => contact.LastActivityAt == null ||
                                   contact.LastActivityAt < activity.CreatedAt
                            ? activity.CreatedAt
                            : contact.LastActivityAt),
                    cancellationToken);

            if (updatedContacts != 1)
            {
                await transaction.RollbackAsync(cancellationToken);
                dbContext.ChangeTracker.Clear();

                return new ActivityRegistrationResult(
                    ActivityRegistrationStatus.ContactNotFound, null);
            }

            var createdAtUtc = DateTime.SpecifyKind(
                activity.CreatedAt, DateTimeKind.Utc);

            dbContext.ActivityDeliveries.AddRange(
                new ActivityDelivery
                {
                    ActivityId = activity.Id,
                    Channel = DeliveryChannel.Notification,
                    Status = DeliveryStatus.Pending
                },
                new ActivityDelivery
                {
                    ActivityId = activity.Id,
                    Channel = DeliveryChannel.Webhook,
                    Status = DeliveryStatus.Pending
                });

            var eventPayload = new ActivityCreatedEventV1(
                activity.Id,
                tenantId,
                contactId,
                title,
                createdAtUtc);

            dbContext.OutboxMessages.Add(new OutboxMessage
            {
                ActivityId = activity.Id,
                EventType = ActivityCreatedEventType,
                Payload = JsonSerializer.Serialize(eventPayload)
            });

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new ActivityRegistrationResult(
                ActivityRegistrationStatus.Created,
                new RegisterActivityResponse(
                    activity.Id,
                    activity.TenantId,
                    activity.ContactId,
                    activity.Title,
                    createdAtUtc));
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            await transaction.RollbackAsync(CancellationToken.None);
            dbContext.ChangeTracker.Clear();

            var winner = await FindByRequestKeyAsync(requestKey, cancellationToken);

            if (winner is null)
            {
                throw;
            }

            return ResolveExisting(winner, requestHash);
        }
    }

    private Task<CrmActivity?> FindByRequestKeyAsync(
        string requestKey,
        CancellationToken cancellationToken) =>
        dbContext.Activities
            .AsNoTracking()
            .SingleOrDefaultAsync(
                activity => activity.RequestKey == requestKey,
                cancellationToken);

    private static ActivityRegistrationResult ResolveExisting(
        CrmActivity existing,
        string requestHash)
    {
        var status = string.Equals(
            existing.RequestHash,
            requestHash,
            StringComparison.Ordinal)
            ? ActivityRegistrationStatus.Duplicate
            : ActivityRegistrationStatus.Conflict;

        var createdAtUtc = DateTime.SpecifyKind(
            existing.CreatedAt, DateTimeKind.Utc);

        return new ActivityRegistrationResult(
            status,
            new RegisterActivityResponse(
                existing.Id,
                existing.TenantId,
                existing.ContactId,
                existing.Title,
                createdAtUtc));
    }

    private static bool IsUniqueConstraintViolation(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException!)
        {
            if (current is SqlException { Number: 2601 or 2627 })
            {
                return true;
            }
        }

        return false;
    }

    private sealed record ActivityCreatedEventV1(
        long ActivityId,
        int TenantId,
        long ContactId,
        string Title,
        DateTime CreatedAt);
}
