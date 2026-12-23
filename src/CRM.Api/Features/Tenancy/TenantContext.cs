namespace CRM.Api.Features.Tenancy;

public sealed class TenantContext
{
    public int TenantId { get; private set; }

    public bool IsResolved { get; private set; }

    internal void SetTenantId(int tenantId)
    {
        TenantId = tenantId;
        IsResolved = true;
    }
}
