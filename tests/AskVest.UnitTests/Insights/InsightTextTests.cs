using AskVest.Modules.Insights.Domain;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests.Insights;

public sealed class InsightTextTests
{
    private static readonly string[] ExpectedKinds = ["earnings", "price_move", "dividend", "other"];
    [Fact]
    public void HeadlineKey_Strips_Case_And_NonAlphanumerics()
    {
        InsightText.HeadlineKey("Sample issuer schedules Q3 results!")
            .ShouldBe("sampleissuerschedulesq3results");
    }

    [Fact]
    public void HeadlineKey_Is_Stable_Across_Whitespace()
    {
        InsightText.HeadlineKey("  A  B  ").ShouldBe(InsightText.HeadlineKey("a b"));
    }

    [Fact]
    public void Kinds_Contains_The_Supported_Set()
    {
        InsightText.Kinds.ShouldBeSubsetOf(ExpectedKinds);
        InsightText.Kinds.Count.ShouldBe(4);
    }
}
