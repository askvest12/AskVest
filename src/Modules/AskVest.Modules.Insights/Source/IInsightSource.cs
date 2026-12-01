namespace AskVest.Modules.Insights.Source;

/// <summary>One raw item fetched from an insights source.</summary>
public sealed record InsightSourceItem(
    string Kind,
    string Label,
    string Headline,
    string Summary,
    string? ImageLink,
    string SourceName,
    string? SourceLink,
    string SourceRef,
    IReadOnlyList<string> Symbols,
    DateTimeOffset PublishedAt);

/// <summary>The only seam to an external news or filings provider.</summary>
public interface IInsightSource
{
    Task<IReadOnlyList<InsightSourceItem>> FetchAsync(CancellationToken cancellationToken = default);
}
