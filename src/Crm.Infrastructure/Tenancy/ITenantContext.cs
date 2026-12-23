namespace CRM.Infrastructure.Tenancy;

/// <summary>
/// Exposes the tenant resolved for the current execution scope.
/// A null TenantId means that no tenant has been resolved; tenant-owned queries must then return no rows.
/// </summary>
public interface ITenantContext
{
    int? TenantId { get; }
}
