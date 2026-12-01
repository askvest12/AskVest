using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;

namespace AskVest.Modules.Portfolio.Configuration;

public sealed class PortfolioOptions
{
    public const string SectionName = "Portfolio";

    public const int MaxWatchlistPageSize = 100;

    public Collection<string> CashEquivalentAssets { get; } = ["USD", "USDC"];

    [Range(1, 500)]
    public int WatchlistMaximum { get; set; } = 50;

    [Range(1, 1_000_000)]
    public int MaxJournalsPerReplay { get; set; } = 20_000;

    [Range(0, 6)]
    public int DisplayDecimals { get; set; } = 2;

    /// <summary>Minutes between intraday portfolio snapshot slots.</summary>
    [Range(5, 240)]
    public int SnapshotIntervalMinutes { get; set; } = 15;

    /// <summary>UTC hour at which the end-of-day snapshot is captured.</summary>
    [Range(0, 23)]
    public int SnapshotEodHourUtc { get; set; } = 22;
}
