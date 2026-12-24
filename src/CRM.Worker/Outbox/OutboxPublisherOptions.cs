namespace CRM.Worker.Outbox;

public sealed class OutboxPublisherOptions
{
    public const string SectionName = "Outbox";
    public bool PublishingEnabled { get; set; }
    public bool CleanupEnabled { get; set; }
    public int BatchSize { get; set; } = 50;
    public int PollingIntervalSeconds { get; set; } = 2;
    public int LeaseDurationSeconds { get; set; } = 60;
    public int FailureRetryDelaySeconds { get; set; } = 15;
    public int RetentionPeriodDays { get; set; } = 30;
    public int CleanupIntervalMinutes { get; set; } = 60;
}
