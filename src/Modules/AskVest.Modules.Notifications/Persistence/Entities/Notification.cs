namespace AskVest.Modules.Notifications.Persistence.Entities;

public sealed class Notification
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string Category { get; set; }
    public required string Book { get; set; }
    public required string Type { get; set; }
    public required string Title { get; set; }
    public required string Body { get; set; }
    public string? ReferenceType { get; set; }
    public string? ReferenceId { get; set; }
    public required string DedupeKey { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public uint Xmin { get; set; }
}
