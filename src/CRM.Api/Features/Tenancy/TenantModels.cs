namespace CRM.Api.Features.Tenancy;
public sealed record CreateTenantRequest(string? Name);
public sealed record TenantResponse(int TenantId, string Name, bool IsActive, DateTime CreatedAt);
public sealed record TenantValidationResponse(bool IsValid, int TenantId, string? Name, bool IsActive);