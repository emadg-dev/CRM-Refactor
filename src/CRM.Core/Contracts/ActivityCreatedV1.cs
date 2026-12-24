namespace CRM.Core.Contracts;

public sealed record ActivityCreatedV1(
    Guid EventId,
    long ActivityId,
    int TenantId,
    long ContactId,
    string Title,
    DateTime CreatedAt);
