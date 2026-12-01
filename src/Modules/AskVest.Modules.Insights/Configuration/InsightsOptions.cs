namespace AskVest.Modules.Insights.Configuration;

public sealed class InsightsOptions
{
    public const string SectionName = "Insights";

    public string SourceProvider { get; set; } = "fake";
    public int IngestionIntervalMinutes { get; set; } = 60;
    public int FeedPageSize { get; set; } = 20;
    public int MaxFeedPageSize { get; set; } = 50;
}
