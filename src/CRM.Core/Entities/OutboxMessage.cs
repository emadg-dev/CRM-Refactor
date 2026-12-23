namespace CRM.Core.Entities;

public class OutboxMessage
{
    public long Id { get; set; }
    public Guid EventId { get; set; }
    public long ActivityId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime? PublishedAt { get; set; }
    public DateTime? LeaseUntil { get; set; }
    public Guid? LeaseToken { get; set; }
    public int AttemptCount { get; set; }
    public string? LastError { get; set; }
}
