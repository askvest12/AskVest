using AskVest.Modules.MarketData.Configuration;
using AskVest.Modules.MarketData.Services;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests.MarketData;

public sealed class ExchangeStatusCalculatorTests
{
    private static ExchangeHoursOptions Weekdays()
    {
        var hours = new ExchangeHoursOptions
        {
            TimeZone = "UTC",
            Open = "09:00",
            Close = "17:00",
        };
        foreach (var day in new[] { 1, 2, 3, 4, 5 })
        {
            hours.Days.Add(day);
        }

        return hours;
    }

    [Fact]
    public void Open_during_the_session()
    {
        var hours = Weekdays();
        var now = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var status = ExchangeStatusCalculator.Evaluate("TEST", hours, now);
        status.Status.ShouldBe("open");
        status.NextOpen.ShouldBe(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Closed_before_open_with_next_open_today()
    {
        var hours = Weekdays();
        var now = new DateTimeOffset(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);
        var status = ExchangeStatusCalculator.Evaluate("TEST", hours, now);
        status.Status.ShouldBe("closed");
        status.NextOpen.ShouldBe(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Friday_evening_next_open_is_monday()
    {
        var hours = Weekdays();
        var now = new DateTimeOffset(2026, 12, 4, 18, 0, 0, TimeSpan.Zero);
        var status = ExchangeStatusCalculator.Evaluate("TEST", hours, now);
        status.Status.ShouldBe("closed");
        status.NextOpen.ShouldBe(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Weekend_is_closed()
    {
        var hours = Weekdays();
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var status = ExchangeStatusCalculator.Evaluate("TEST", hours, now);
        status.Status.ShouldBe("closed");
        status.NextOpen.ShouldBe(new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Invalid_configuration_reports_unknown()
    {
        var hours = new ExchangeHoursOptions { TimeZone = "Not/AZone", Open = "09:00", Close = "17:00" };
        hours.Days.Add(1);
        var status = ExchangeStatusCalculator.Evaluate(
            "TEST", hours, TimeProvider.System.GetUtcNow());
        status.Status.ShouldBe("unknown");
        status.NextOpen.ShouldBeNull();
    }
}
