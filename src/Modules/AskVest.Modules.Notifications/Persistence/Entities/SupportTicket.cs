namespace AskVest.Modules.Notifications.Persistence.Entities;

public sealed class SupportTicket
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Category { get; set; }
    public required string Message { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public uint Xmin { get; set; }
}
