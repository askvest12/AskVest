using AskVest.Modules.MarketData.Configuration;

namespace AskVest.Modules.MarketData.Services;

/// <summary>
/// Computes open, closed and next-open for one exchange from its configured
/// weekly session. Overnight sessions (close before open) are not supported.
/// </summary>
internal static class ExchangeStatusCalculator
{
    private const int MaxLookAheadDays = 14;

    public static ExchangeStatus Evaluate(
        string exchange,
        ExchangeHoursOptions hours,
        DateTimeOffset utcNow)
    {
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(hours.TimeZone, out var timeZone)
            || !TimeOnly.TryParse(hours.Open, out var open)
            || !TimeOnly.TryParse(hours.Close, out var close)
            || hours.Days.Count == 0)
        {
            return new ExchangeStatus(exchange, "unknown", utcNow, null);
        }

        var localNow = TimeZoneInfo.ConvertTime(utcNow, timeZone);
        var today = DateOnly.FromDateTime(localNow.DateTime);
        for (var offset = 0; offset <= MaxLookAheadDays; offset++)
        {
            var day = today.AddDays(offset);
            var isoDay = IsoDay(day);
            if (!hours.Days.Contains(isoDay))
            {
                continue;
            }

            var openUtc = SessionBoundaryUtc(day, open, timeZone);
            var closeUtc = SessionBoundaryUtc(day, close, timeZone);
            if (closeUtc <= openUtc)
            {
                continue;
            }

            if (utcNow >= openUtc && utcNow < closeUtc)
            {
                var nextOpen = NextSessionOpen(day.AddDays(1), hours, timeZone, utcNow);
                return new ExchangeStatus(exchange, "open", utcNow, nextOpen);
            }

            if (utcNow < openUtc)
            {
                return new ExchangeStatus(exchange, "closed", utcNow, openUtc);
            }
        }

        return new ExchangeStatus(exchange, "closed", utcNow, null);
    }

    private static DateTimeOffset? NextSessionOpen(
        DateOnly fromDay,
        ExchangeHoursOptions hours,
        TimeZoneInfo timeZone,
        DateTimeOffset utcNow)
    {
        for (var offset = 0; offset <= MaxLookAheadDays; offset++)
        {
            var day = fromDay.AddDays(offset);
            if (!hours.Days.Contains(IsoDay(day)) || !TimeOnly.TryParse(hours.Open, out var open))
            {
                continue;
            }

            var openUtc = SessionBoundaryUtc(day, open, timeZone);
            if (openUtc > utcNow)
            {
                return openUtc;
            }
        }

        return null;
    }

    private static int IsoDay(DateOnly day)
        => day.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)day.DayOfWeek;

    private static DateTimeOffset SessionBoundaryUtc(DateOnly day, TimeOnly time, TimeZoneInfo timeZone)
        => TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(time), timeZone);

    internal sealed record ExchangeStatus(
        string Exchange,
        string Status,
        DateTimeOffset AsOf,
        DateTimeOffset? NextOpen);
}
