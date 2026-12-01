namespace AskVest.Modules.Insights.Persistence.Entities;

public sealed class Insight
{
    public Guid Id { get; set; }
    public required string Kind { get; set; }
    public required string Label { get; set; }
    public required string Headline { get; set; }
    public required string HeadlineKey { get; set; }
    public required string Summary { get; set; }
    public string? ImageLink { get; set; }
    public required string SourceName { get; set; }
    public string? SourceLink { get; set; }
    public required string SourceRef { get; set; }
    public decimal? PercentMove { get; set; }
    public List<string> InstrumentIds { get; set; } = [];
    public required string Status { get; set; }
    public DateTimeOffset PublishedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public uint Xmin { get; set; }
}
