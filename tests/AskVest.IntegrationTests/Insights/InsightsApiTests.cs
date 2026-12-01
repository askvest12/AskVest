using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AskVest.IntegrationTests.Catalog;
using AskVest.IntegrationTests.Compliance;
using AskVest.IntegrationTests.Identity;
using AskVest.IntegrationTests.Infrastructure;
using AskVest.Modules.Catalog.Import.Data;
using AskVest.Modules.Insights.Services;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Insights;

[Collection(PostgresCollectionDefinition.Name)]
public sealed class InsightsApiTests(PostgresFixture fixture) : IAsyncLifetime
{
    private AuthApiFactory _factory = null!;

    // The catalog and insights tables are shared across the collection, so
    // seeding once per class keeps every test on the same instrument ids.
    private static readonly string SharedSuffix = CatalogImportTestData.Suffix();
    private static bool _seeded;

    public async ValueTask InitializeAsync()
    {
        var suffix = SharedSuffix;
        var settings = new Dictionary<string, string?>(ComplianceTestUsers.Settings())
        {
            ["MarketData:Enabled"] = "true",
            ["MarketData:Provider"] = "fake",
            ["MarketData:Fake:Session"] = "regular",
        };
        _factory = ComplianceTestUsers.CreateFactory(fixture, settings);
        _factory.CreateClient();

        var instruments = new[]
        {
            CatalogImportTestData.Instrument($"ins-shfx-{suffix}") with { Symbol = "SHFX", Name = "Sample Holdings FX" },
            CatalogImportTestData.Instrument($"ins-sapl-{suffix}") with { Symbol = "SAPL", Name = "Sample Alpha" },
        };
        if (!_seeded)
        {
            var imported = await CatalogImportTestData.ImportFolderAsync(
                fixture, [], [], instruments, TestContext.Current.CancellationToken);
            imported.IsSuccess.ShouldBeTrue(imported.Error?.Message);

            await using var scope = _factory.Services.CreateAsyncScope();
        var ingestion = scope.ServiceProvider.GetRequiredService<InsightIngestionService>();
        // The hosted job may already have ingested; the call is idempotent either way.
        await ingestion.IngestAsync(TestContext.Current.CancellationToken);
        // A second pass must dedupe on source ref and headline.
            (await ingestion.IngestAsync(TestContext.Current.CancellationToken)).ShouldBe(0);
            var db = scope.ServiceProvider.GetRequiredService<AskVest.Modules.Insights.Persistence.InsightsDbContext>();
            (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.CountAsync(
                db.Insights, TestContext.Current.CancellationToken)).ShouldBe(3);
            _seeded = true;
        }
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private HttpClient Client() => _factory.CreateClient();

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
        => await ComplianceTestUsers.DataAsync(response);

    private async Task<string> UserAsync()
        => await ComplianceTestUsers.CreateVerifiedUserAsync(_factory);

    [Fact]
    public async Task Feed_Returns_Published_Insights_With_Disclaimer_And_Labels()
    {
        var token = await UserAsync();
        var response = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/insights").Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = await DataAsync(response);
        data.GetProperty("disclaimer").GetString()!.ShouldContain("not investment advice");
        var items = data.GetProperty("items").EnumerateArray().ToList();
        items.Count.ShouldBe(3);
        foreach (var item in items)
        {
            item.GetProperty("label").GetString().ShouldBeOneOf("fact", "interpretation");
        }
        items.ShouldAllBe(item => item.GetProperty("headline").GetString()!.Length > 0);
        items.ShouldAllBe(item => item.GetProperty("sourceName").GetString()!.Length > 0);
        items.ShouldAllBe(item => item.GetProperty("publishedAt").GetString()!.Length > 0);
        var fact = items.Single(item => item.GetProperty("kind").GetString() == "earnings");
        fact.GetProperty("sourceLink").GetString().ShouldNotBeNull();
        fact.GetProperty("instrumentIds").EnumerateArray()
            .Select(id => id.GetString()).ShouldContain(id => id!.StartsWith("ins-shfx-", StringComparison.Ordinal));
        var interpretation = items.Single(item => item.GetProperty("label").GetString() == "interpretation");
        interpretation.GetProperty("kind").GetString().ShouldBe("other");
    }

    [Fact]
    public async Task Feed_Filters_By_Kind_And_Ticker_And_Paginates()
    {
        var token = await UserAsync();
        var kindResponse = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/insights?kind=earnings").Auth(token),
            TestContext.Current.CancellationToken);
        var kindData = await DataAsync(kindResponse);
        kindData.GetProperty("items").EnumerateArray().Count().ShouldBe(1);

        var tickerResponse = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/insights?instrumentId=ins-sapl-x").Auth(token),
            TestContext.Current.CancellationToken);
        var tickerData = await DataAsync(tickerResponse);
        tickerData.GetProperty("items").EnumerateArray().Count().ShouldBe(0);

        var pageResponse = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/insights?limit=2").Auth(token),
            TestContext.Current.CancellationToken);
        var page = await DataAsync(pageResponse);
        page.GetProperty("items").EnumerateArray().Count().ShouldBe(2);
        page.GetProperty("hasMore").GetBoolean().ShouldBeTrue();
        var cursor = page.GetProperty("nextCursor").GetString();
        cursor.ShouldNotBeNull();

        var nextResponse = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"/api/v1/insights?limit=2&cursor={Uri.EscapeDataString(cursor!)}").Auth(token),
            TestContext.Current.CancellationToken);
        var next = await DataAsync(nextResponse);
        next.GetProperty("items").EnumerateArray().Count().ShouldBe(1);
        next.GetProperty("hasMore").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Detail_Returns_Item_And_Unpublished_Items_Are_Hidden()
    {
        var token = await UserAsync();
        var listResponse = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/insights?kind=other").Auth(token),
            TestContext.Current.CancellationToken);
        var itemId = (await DataAsync(listResponse)).GetProperty("items").EnumerateArray()
            .Single().GetProperty("id").GetGuid();

        var detailResponse = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"/api/v1/insights/{itemId}").Auth(token),
            TestContext.Current.CancellationToken);
        detailResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var detail = await DataAsync(detailResponse);
        detail.GetProperty("disclaimer").GetString()!.ShouldContain("not investment advice");
        detail.GetProperty("insight").GetProperty("id").GetGuid().ShouldBe(itemId);

        await using var scope = _factory.Services.CreateAsyncScope();
        var op = scope.ServiceProvider.GetRequiredService<AskVest.Modules.Insights.Contracts.IInsightsOperator>();
        (await op.UnpublishAsync(itemId, TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();

        var hiddenResponse = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"/api/v1/insights/{itemId}").Auth(token),
            TestContext.Current.CancellationToken);
        hiddenResponse.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var gone = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/insights?kind=other").Auth(token),
            TestContext.Current.CancellationToken);
        (await DataAsync(gone)).GetProperty("items").EnumerateArray().Count().ShouldBe(0);

        // Restore the shared fixture state for the other tests in this class.
        (await op.RepublishAsync(itemId, TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Personalized_Feed_Boosts_Watched_Tickers()
    {
        var token = await UserAsync();
        // The watchlist id is the catalog instrument id; find the SAPL one.
        string saplId;
        await using (var catalogScope = _factory.Services.CreateAsyncScope())
        {
            var instruments = await catalogScope.ServiceProvider
                .GetRequiredService<AskVest.Modules.Catalog.Contracts.ICatalog>()
                .ListActiveInstrumentsAsync(TestContext.Current.CancellationToken);
            saplId = instruments.Single(i => i.Symbol == "SAPL").Id;
        }
        var addResponse = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Put, $"/api/v1/watchlist/{saplId}").Auth(token),
            TestContext.Current.CancellationToken);
        addResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        var personalized = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/insights?personalized=true").Auth(token),
            TestContext.Current.CancellationToken);
        var items = (await DataAsync(personalized)).GetProperty("items").EnumerateArray().ToList();
        items[0].GetProperty("boosted").GetBoolean().ShouldBeTrue();
        items[0].GetProperty("instrumentIds").EnumerateArray()
            .Select(id => id.GetString()).ShouldContain(saplId);

        var plain = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/insights").Auth(token),
            TestContext.Current.CancellationToken);
        (await DataAsync(plain)).GetProperty("items").EnumerateArray()
            .ShouldAllBe(item => !item.GetProperty("boosted").GetBoolean());
    }
}
