namespace CRM.Api.Features.Tenancy;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TenantContextRequiredAttribute : Attribute;
