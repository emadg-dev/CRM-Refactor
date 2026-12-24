namespace CRM.Worker.Notifications;

public sealed class NotificationRetryOptions
{
    public const string SectionName = "NotificationRetry";

    public int PollingIntervalSeconds { get; set; } = 5;
    public int BatchSize { get; set; } = 50;
}