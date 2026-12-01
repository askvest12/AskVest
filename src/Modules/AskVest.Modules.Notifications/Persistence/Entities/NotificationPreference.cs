namespace AskVest.Modules.Notifications.Persistence.Entities;

public sealed class NotificationPreference
{
    public Guid UserId { get; set; }
    public required string Category { get; set; }
    public bool Enabled { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public uint Xmin { get; set; }
}
