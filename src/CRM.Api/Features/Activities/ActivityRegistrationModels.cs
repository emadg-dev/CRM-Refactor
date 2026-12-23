namespace CRM.Api.Features.Activities;

public sealed record RegisterActivityRequest(
    long ContactId,
    string? Title);

public sealed record RegisterActivityResponse(
    long ActivityId,
    int TenantId,
    long ContactId,
    string Title,
    DateTime CreatedAt);

public enum ActivityRegistrationStatus
{
    Created,
    Duplicate,
    Conflict,
    ContactNotFound
}

public sealed record ActivityRegistrationResult(
    ActivityRegistrationStatus Status,
    RegisterActivityResponse? Response);
