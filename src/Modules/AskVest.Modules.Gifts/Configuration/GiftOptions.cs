namespace AskVest.Modules.Gifts.Configuration;

public sealed class GiftOptions
{
    public const string SectionName = "Gifts";

    public int ExpiryDays { get; set; } = 30;
    public int MaxPendingOutgoing { get; set; } = 20;
    public int MaxSentPerDay { get; set; } = 10;
    public int MaxReceivedPerDay { get; set; } = 20;
    public int ClaimMaxAttempts { get; set; } = 10;
    public decimal MaxCashAmount { get; set; } = 100000m;
    public decimal MaxTokenQuantity { get; set; } = 100000m;
    public int ExpiryJobIntervalSeconds { get; set; } = 300;
    public int ExpiryJobBatchSize { get; set; } = 100;
}
