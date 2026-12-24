namespace CRM.Worker.Webhooks;

public sealed class WebhookDeliveryOptions
{
    public const string SectionName = "WebhookDelivery";

    public int MaxAttempts { get; set; } = 5;
    public int HttpTimeoutSeconds { get; set; } = 15;
    public int LeaseDurationSeconds { get; set; } = 60;
    public int RetryBaseDelaySeconds { get; set; } = 60;
    public int PollingIntervalSeconds { get; set; } = 2;
    public int BatchSize { get; set; } = 50;
}
