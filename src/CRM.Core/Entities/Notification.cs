namespace CRM.Core.Entities;

public class Notification
{
    public long Id { get; set; }
    public long ActivityId { get; set; }
    public DateTime CreatedAt { get; set; }
}
