namespace CRM.Core.Entities;

public class CntContact
{
    public long Id { get; set; }
    public int TenantId { get; set; }
    public DateTime? LastActivityAt { get; set; }
}