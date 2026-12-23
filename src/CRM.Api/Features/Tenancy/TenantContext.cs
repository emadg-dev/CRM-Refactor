using CRM.Infrastructure.Tenancy;

namespace CRM.Api.Features.Tenancy;

public sealed class TenantContext : ITenantContext
{
    public int TenantId { get; private set; }

    public bool IsResolved { get; private set; }

    int? ITenantContext.TenantId => IsResolved ? TenantId : null;

    internal void SetTenantId(int tenantId)
    {
        TenantId = tenantId;
        IsResolved = true;
    }
}
