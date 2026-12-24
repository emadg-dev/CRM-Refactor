using CRM.Core.Enums;

namespace CRM.Core.Entities;

public sealed class TenantWebhookEndpoint
{
    public int TenantId { get; set; }
    public string Url { get; set; } = string.Empty;
    public bool IsEnabled { get; set; }
    public WebhookAuthenticationType AuthenticationType { get; set; } = WebhookAuthenticationType.None;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
