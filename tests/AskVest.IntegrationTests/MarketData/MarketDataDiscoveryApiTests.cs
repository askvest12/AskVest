using System.Net;
using System.Text.Json;
using AskVest.IntegrationTests.Catalog;
using AskVest.IntegrationTests.Compliance;
using AskVest.IntegrationTests.Identity;
using AskVest.IntegrationTests.Infrastructure;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.MarketData;

[Collection(PostgresCollectionDefinition.Name)]
public sealed class MarketDataDiscoveryApiTests(PostgresFixture fixture) : IAsyncLifetime
{
    private AuthApiFactory _factory = null!;
    private readonly List<string> _ids = [];

    public async ValueTask InitializeAsync()
    {
        var suffix = CatalogImportTestData.Suffix();
        var settings = new Dictionary<string, string?>(ComplianceTestUsers.Settings())
        {
            ["MarketData:PollIntervalSeconds"] = "3600",
            ["MarketData:BatchSize"] = "50",
            ["MarketData:LiveThresholdSeconds"] = "30",
            ["MarketData:StaleThresholdSeconds"] = "300",
            ["MarketData:Popular:0"] = $"instr-disc-1-{suffix}",
            ["MarketData:Popular:1"] = $"instr-disc-etf-{suffix}",
            ["MarketData:Exchanges:NMS:TimeZone"] = "UTC",
            ["MarketData:Exchanges:NMS:Open"] = "00:00",
            ["MarketData:Exchanges:NMS:Close"] = "23:59",
            ["MarketData:Exchanges:NMS:Days:0"] = "1",
            ["MarketData:Exchanges:NMS:Days:1"] = "2",
            ["MarketData:Exchanges:NMS:Days:2"] = "3",
            ["MarketData:Exchanges:NMS:Days:3"] = "4",
            ["MarketData:Exchanges:NMS:Days:4"] = "5",
            ["MarketData:Exchanges:NMS:Days:5"] = "6",
            ["MarketData:Exchanges:NMS:Days:6"] = "7",
        };
        _factory = ComplianceTestUsers.CreateFactory(fixture, settings);
        _factory.CreateClient();

        var token = CatalogImportTestData.Token(
            address: $"0x{string.Concat(Enumerable.Repeat(suffix, 5))}",
            assetCode: $"DSC1{suffix}");
        var instruments = new[]
        {
            CatalogImportTestData.Instrument($"instr-disc-1-{suffix}", [token]) with
            {
                Symbol = $"DSC{suffix}",
                Name = "Discovery Alpha Corporation",
                Sector = "Technology",
                ListingExchange = "NMS",
                LogoLink = "https://example.com/logo.png",
            },
            CatalogImportTestData.Instrument($"instr-disc-2-{suffix}", null) with
            {
                Symbol = $"DSE{suffix}",
                Name = "Discovery Beta Industries",
                Sector = "Energy",
                ListingExchange = "NMS",
            },
            CatalogImportTestData.Instrument($"instr-disc-etf-{suffix}", null) with
            {
                Kind = "etf",
                Symbol = $"DSETF{suffix}",
                Name = "Discovery Global Fund",
                Sector = "Diversified",
                ListingExchange = "NMS",
            },
            CatalogImportTestData.Instrument($"instr-disc-bill-{suffix}", null) with
            {
                Kind = "tbill",
                Symbol = $"DSTB{suffix}",
                Name = "Discovery Treasury Bill",
                Sector = "Fixed Income",
                ListingExchange = "NMS",
            },
        };
        var result = await CatalogImportTestData.ImportFolderAsync(
            fixture,
            [CatalogImportTestData.Chain()],
            [CatalogImportTestData.Issuer()],
            instruments,
            TestContext.Current.CancellationToken);
        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        _ids.AddRange(instruments.Select(i => i.Id));

        var accessToken = await ComplianceTestUsers.CreateVerifiedUserAsync(_factory);
        using var probe = await _factory.CreateClient().SendAsync(
            ComplianceTestUsers.Post("/api/v1/diagnostics/marketdata-scenario", new { scenario = "normal" })
                .Auth(accessToken),
            TestContext.Current.CancellationToken);
        probe.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task<string> TokenAsync() => await ComplianceTestUsers.CreateVerifiedUserAsync(_factory);

    private async Task<JsonElement> GetDataAsync(string path, string token)
    {
        using var response = await _factory.CreateClient().SendAsync(
            ComplianceTestUsers.Get(path).Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await ComplianceTestUsers.DataAsync(response);
    }

    [Fact]
    public async Task Search_ranks_exact_symbol_then_prefix_then_name()
    {
        var token = await TokenAsync();
        var suffix = _ids[0].Split('-')[^1];
        var exact = $"DSC{suffix}";
        var data = await GetDataAsync($"/api/v1/marketdata/search?q={exact}", token);
        var items = data.EnumerateArray().ToList();
        items.ShouldNotBeEmpty();
        items[0].GetProperty("symbol").GetString().ShouldBe(exact);
        items[0].GetProperty("watched").GetBoolean().ShouldBeFalse();
        items[0].GetProperty("tokenized").GetBoolean().ShouldBeTrue();
        items[0].GetProperty("price").ValueKind.ShouldBe(JsonValueKind.Object);

        var prefixSymbol = exact[..2];
        var prefix = await GetDataAsync($"/api/v1/marketdata/search?q={prefixSymbol}", token);
        var prefixItems = prefix.EnumerateArray().ToList();
        prefixItems.ShouldNotBeEmpty();
        prefixItems.ShouldAllBe(i =>
            i.GetProperty("symbol").GetString()!.StartsWith(prefixSymbol, StringComparison.OrdinalIgnoreCase));

        var byName = await GetDataAsync("/api/v1/marketdata/search?q=Treasury%20Bill", token);
        byName.EnumerateArray().Single().GetProperty("kind").GetString().ShouldBe("tbill");
    }

    [Fact]
    public async Task Search_rejects_missing_and_oversized_queries()
    {
        var token = await TokenAsync();
        var client = _factory.CreateClient();
        foreach (var path in new[] { "/api/v1/marketdata/search", "/api/v1/marketdata/search?q=" })
        {
            using var response = await client.SendAsync(
                ComplianceTestUsers.Get(path).Auth(token),
                TestContext.Current.CancellationToken);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        using var longQuery = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/marketdata/search?q={new string('x', 101)}").Auth(token),
            TestContext.Current.CancellationToken);
        longQuery.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Popular_returns_configured_order_with_prices()
    {
        var token = await TokenAsync();
        var data = await GetDataAsync("/api/v1/marketdata/popular", token);
        var items = data.EnumerateArray().ToList();
        items.Count.ShouldBe(2);
        items[0].GetProperty("instrumentId").GetString().ShouldBe(_ids[0]);
        items[1].GetProperty("instrumentId").GetString().ShouldBe(_ids[2]);
        items[0].GetProperty("price").GetProperty("price").ValueKind.ShouldBe(JsonValueKind.String);
    }

    [Fact]
    public async Task Explore_filters_by_kind_sector_and_tokenized_with_cursor()
    {
        var token = await TokenAsync();
        var etfs = await GetDataAsync("/api/v1/marketdata/explore?kind=etf", token);
        etfs.GetProperty("items").EnumerateArray().ShouldAllBe(i =>
            i.GetProperty("kind").GetString() == "etf");

        var tokenized = await GetDataAsync("/api/v1/marketdata/explore?tokenized=true", token);
        var tokenizedItems = tokenized.GetProperty("items").EnumerateArray().ToList();
        tokenizedItems.ShouldNotBeEmpty();
        tokenizedItems.ShouldAllBe(i => i.GetProperty("tokenized").GetBoolean());
        tokenizedItems.ShouldContain(i => i.GetProperty("instrumentId").GetString() == _ids[0]);

        var page1 = await GetDataAsync("/api/v1/marketdata/explore?limit=2", token);
        page1.GetProperty("hasMore").GetBoolean().ShouldBeTrue();
        var cursor = page1.GetProperty("nextCursor").GetString();
        cursor.ShouldNotBeNull();
        var page2 = await GetDataAsync(
            $"/api/v1/marketdata/explore?limit=2&cursor={Uri.EscapeDataString(cursor!)}", token);
        var symbols1 = page1.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("symbol").GetString()).ToList();
        var symbols2 = page2.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("symbol").GetString()).ToList();
        symbols1.Intersect(symbols2).ShouldBeEmpty();
    }

    [Fact]
    public async Task Explore_rejects_bad_tokenized_filter()
    {
        var token = await TokenAsync();
        using var response = await _factory.CreateClient().SendAsync(
            ComplianceTestUsers.Get("/api/v1/marketdata/explore?tokenized=maybe").Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Categories_and_top_movers_return_prices()
    {
        var token = await TokenAsync();
        var categories = await GetDataAsync("/api/v1/marketdata/explore/categories", token);
        categories.GetProperty("kinds").EnumerateArray()
            .ShouldContain(k => k.GetProperty("name").GetString() == "tbill");
        categories.GetProperty("sectors").EnumerateArray()
            .ShouldContain(s => s.GetProperty("name").GetString() == "Fixed Income");

        var movers = await GetDataAsync("/api/v1/marketdata/explore/top-movers?direction=gainers", token);
        var items = movers.EnumerateArray().ToList();
        items.ShouldNotBeEmpty();
        items[0].GetProperty("price").GetProperty("dailyChangePercent").ValueKind.ShouldBe(JsonValueKind.String);

        using var badDirection = await _factory.CreateClient().SendAsync(
            ComplianceTestUsers.Get("/api/v1/marketdata/explore/top-movers?direction=sideways").Auth(token),
            TestContext.Current.CancellationToken);
        badDirection.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Watched_flag_tracks_the_callers_watchlist()
    {
        var watcher = await TokenAsync();
        var other = await TokenAsync();
        var client = _factory.CreateClient();

        using var add = await client.SendAsync(
            new HttpRequestMessage(
                HttpMethod.Put,
                new Uri($"/api/v1/watchlist/{_ids[1]}", UriKind.Relative))
            {
                Headers = { Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", watcher) },
            },
            TestContext.Current.CancellationToken);
        add.StatusCode.ShouldBe(HttpStatusCode.OK);

        var symbol = (await GetDataAsync("/api/v1/marketdata/search?q=DSE", watcher))
            .EnumerateArray()
            .Single(i => i.GetProperty("instrumentId").GetString() == _ids[1]);
        symbol.GetProperty("watched").GetBoolean().ShouldBeTrue();

        var popular = await GetDataAsync("/api/v1/marketdata/popular", watcher);
        popular.EnumerateArray()
            .Single(i => i.GetProperty("instrumentId").GetString() == _ids[0])
            .GetProperty("watched").GetBoolean().ShouldBeFalse();

        var explore = await GetDataAsync("/api/v1/marketdata/explore?limit=50", watcher);
        var watchedItem = explore.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("instrumentId").GetString() == _ids[1]);
        watchedItem.GetProperty("watched").GetBoolean().ShouldBeTrue();

        var otherSearch = await GetDataAsync("/api/v1/marketdata/search?q=DSE", other);
        otherSearch.EnumerateArray()
            .Single(i => i.GetProperty("instrumentId").GetString() == _ids[1])
            .GetProperty("watched").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Status_reports_configured_and_unknown_exchanges()
    {
        var token = await TokenAsync();
        var data = await GetDataAsync("/api/v1/marketdata/status", token);
        var exchanges = data.EnumerateArray().ToList();
        exchanges.ShouldContain(e => e.GetProperty("exchange").GetString() == "NMS");
        var nms = exchanges.Single(e => e.GetProperty("exchange").GetString() == "NMS");
        nms.GetProperty("status").GetString().ShouldBeOneOf("open", "closed");
    }

    [Fact]
    public async Task History_returns_ordered_points_for_each_range()
    {
        var token = await TokenAsync();
        foreach (var (range, interval) in new[] { ("1d", "15m"), ("1w", "1h"), ("1m", "1d"), ("1y", "1wk"), ("all", "1wk") })
        {
            var data = await GetDataAsync(
                $"/api/v1/marketdata/instruments/{_ids[1]}/history?range={range}", token);
            data.GetProperty("interval").GetString().ShouldBe(interval);
            var points = data.GetProperty("points").EnumerateArray().ToList();
            points.ShouldNotBeEmpty();
            points.Select(p => p.GetProperty("openTime").GetString())
                .ShouldBeInOrder();
        }
    }

    [Fact]
    public async Task History_sparkline_variant_caps_points_and_validates_range()
    {
        var token = await TokenAsync();
        var sparkline = await GetDataAsync(
            $"/api/v1/marketdata/instruments/{_ids[1]}/history?range=1w&sparkline=true", token);
        sparkline.GetProperty("sparkline").GetBoolean().ShouldBeTrue();
        sparkline.GetProperty("points").EnumerateArray().Count().ShouldBeLessThanOrEqualTo(40);

        using var badRange = await _factory.CreateClient().SendAsync(
            ComplianceTestUsers.Get($"/api/v1/marketdata/instruments/{_ids[1]}/history?range=5y").Auth(token),
            TestContext.Current.CancellationToken);
        badRange.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var missing = await _factory.CreateClient().SendAsync(
            ComplianceTestUsers.Get("/api/v1/marketdata/instruments/instr-nope/history?range=1d").Auth(token),
            TestContext.Current.CancellationToken);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Stream_rejects_unknown_symbols_and_streams_prices()
    {
        var token = await TokenAsync();
        var client = _factory.CreateClient();
        using var bad = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/marketdata/stream?symbols=instr-nope").Auth(token),
            TestContext.Current.CancellationToken);
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var response = await client.SendAsync(
            new HttpRequestMessage(
                HttpMethod.Get,
                new Uri($"/api/v1/marketdata/stream?symbols={_ids[1]}", UriKind.Relative))
            {
                Headers = { Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token) },
            },
            HttpCompletionOption.ResponseHeadersRead,
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/event-stream");

        using var stream = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
        var buffer = new byte[8192];
        var read = 0;
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(15);
        var text = "";
        while (read < buffer.Length && TimeProvider.System.GetUtcNow() < deadline)
        {
            var chunk = await stream.ReadAsync(buffer.AsMemory(read), TestContext.Current.CancellationToken);
            if (chunk == 0)
            {
                break;
            }

            read += chunk;
            text = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
            if (text.Contains("event: prices", StringComparison.Ordinal))
            {
                break;
            }
        }

        text.ShouldContain("event: prices");
        text.ShouldContain(_ids[1]);
    }
}
