namespace AskVest.Modules.Gifts.Persistence.Entities;

public sealed class Gift
{
    public Guid Id { get; set; }
    public Guid SenderUserId { get; set; }
    public Guid RecipientUserId { get; set; }
    public required string RecipientEmail { get; set; }
    public required string Kind { get; set; }
    public required string AssetCode { get; set; }
    public Guid? TokenId { get; set; }
    public string? InstrumentId { get; set; }
    public decimal Amount { get; set; }
    public string? Message { get; set; }
    public required string Status { get; set; }
    public required string ClaimCodeHash { get; set; }
    public int ClaimAttempts { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public required string IdempotencyKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public uint Xmin { get; set; }
}
