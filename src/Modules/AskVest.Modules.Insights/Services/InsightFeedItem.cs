using AskVest.Modules.Insights.Domain;
using AskVest.Modules.Insights.Persistence.Entities;

namespace AskVest.Modules.Insights.Services;

internal sealed record InsightFeedItem(
    Guid Id,
    string Kind,
    string Label,
    string Headline,
    string Summary,
    string? ImageLink,
    string SourceName,
    string? SourceLink,
    decimal? PercentMove,
    IReadOnlyList<string> InstrumentIds,
    DateTimeOffset PublishedAt,
    bool Boosted)
{
    public static InsightFeedItem From(Insight insight, bool boosted)
        => new(
            insight.Id,
            insight.Kind,
            insight.Label,
            insight.Headline,
            insight.Summary,
            insight.ImageLink,
            insight.SourceName,
            insight.SourceLink,
            insight.PercentMove,
            insight.InstrumentIds,
            insight.PublishedAt,
            boosted);
}
