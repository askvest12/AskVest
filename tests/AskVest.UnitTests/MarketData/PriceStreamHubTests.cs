using AskVest.Modules.MarketData.Services;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests.MarketData;

public sealed class PriceStreamHubTests
{
    [Fact]
    public void Publish_reaches_only_subscribers_watching_changed_ids()
    {
        var hub = new PriceStreamHub();
        using var match = hub.Subscribe(new HashSet<string> { "a", "b" }, 4);
        using var other = hub.Subscribe(new HashSet<string> { "z" }, 4);

        hub.Publish(["a"]);

        match.Reader.TryRead(out var tick).ShouldBeTrue();
        tick!.InstrumentIds.ShouldBe(["a"]);
        other.Reader.TryRead(out _).ShouldBeFalse();
    }

    [Fact]
    public void Dispose_removes_the_subscription()
    {
        var hub = new PriceStreamHub();
        var subscription = hub.Subscribe(new HashSet<string> { "a" }, 4);
        subscription.Dispose();
        hub.SubscriberCount.ShouldBe(0);

        hub.Publish(["a"]);
        subscription.Reader.TryRead(out _).ShouldBeFalse();
    }

    [Fact]
    public void Publish_with_no_changes_writes_nothing()
    {
        var hub = new PriceStreamHub();
        using var subscription = hub.Subscribe(new HashSet<string> { "a" }, 4);
        hub.Publish([]);
        subscription.Reader.TryRead(out _).ShouldBeFalse();
    }
}
