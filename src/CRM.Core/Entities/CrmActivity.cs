using CRM.Core.Enums;

namespace CRM.Core.Entities;

public class CrmActivity
{
    public long Id { get; set; }
    public int TenantId { get; set; }
    public long ContactId { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public bool WebhookSent { get; set; }
    public bool NotificationCreated { get; set; }
    public string? RequestKey { get; set; }
    public string? RequestHash { get; set; }
}
