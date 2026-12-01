using System.Net;
using System.Text.Json;
using AskVest.IntegrationTests.Catalog;
using AskVest.IntegrationTests.Compliance;
using AskVest.IntegrationTests.Identity;
using AskVest.IntegrationTests.Infrastructure;
using AskVest.Modules.Catalog.Import.Data;
using AskVest.Modules.Compliance.Providers;
using AskVest.Modules.Funding.Domain;
using AskVest.Modules.Funding.Persistence;
using AskVest.Modules.Funding.Persistence.Entities;
using AskVest.Modules.Ledger.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Portfolio;

[Collection(PostgresCollectionDefinition.Name)]
public sealed class ActivityFeedTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string WebhookSecret = "test-kyc-webhook-secret-0123456789abcdef";

    private AuthApiFactory _factory = null!;
    private string _instrumentId = null!;

    public async ValueTask InitializeAsync()
    {
        var suffix = CatalogImportTestData.Suffix();
        _instrumentId = $"instr-af-{suffix}";

        var settings = new Dictionary<string, string?>(ComplianceTestUsers.Settings())
        {
            ["MarketData:Enabled"] = "true",
            ["MarketData:Provider"] = "fake",
            ["MarketData:PollIntervalSeconds"] = "3600",
            ["MarketData:Fake:Scenario"] = "normal",
            ["MarketData:Fake:Session"] = "regular",
            ["MarketData:Fake:DelayMinutes"] = "15",
            ["Practice:ResetCooldownHours"] = "0",
        };
        _factory = ComplianceTestUsers.CreateFactory(fixture, settings);
        _factory.CreateClient();

        var chains = new[] { CatalogImportTestData.Chain("eip155:11155111", "enabled") };
        var issuers = new[] { CatalogImportTestData.Issuer("issuer-af") };
        var instruments = new[]
        {
            CatalogImportTestData.Instrument(_instrumentId, null) with
            {
                Symbol = $"AF{suffix[..4]}",
                ListingExchange = "NMS",
            },
        };
        var imported = await CatalogImportTestData.ImportFolderAsync(
            fixture, chains, issuers, instruments, TestContext.Current.CancellationToken);
        imported.IsSuccess.ShouldBeTrue(imported.Error?.Message);
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private HttpClient Client() => _factory.CreateClient();

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
        => await ComplianceTestUsers.DataAsync(response);

    private async Task<string> PracticeEligibleUserAsync(HttpClient client)
    {
        var token = await ComplianceTestUsers.CreateVerifiedUserAsync(_factory);
        await ComplianceTestUsers.AcceptDocumentsAsync(
            client, token, ("terms", "v1", new string('a', 64)), ("privacy", "v1", new string('b', 64)));
        await ComplianceTestUsers.SetCountryAsync(client, token, "NG");
        return token;
    }

    private async Task<string> RealEligibleUserAsync(HttpClient client)
    {
        var token = await PracticeEligibleUserAsync(client);
        await ComplianceTestUsers.AcceptDocumentsAsync(
            client, token,
            ("risk_disclosure", "v1", new string('c', 64)),
            ("token_disclosure", "v1", new string('d', 64)));

        using var start = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/compliance/kyc/start", new { }).Auth(token),
            TestContext.Current.CancellationToken);
        start.StatusCode.ShouldBe(HttpStatusCode.OK);
        var reference = (await DataAsync(start)).GetProperty("providerReference").GetString()!;

        var body = JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["eventId"] = $"evt-{Guid.CreateVersion7():N}",
            ["providerReference"] = reference,
            ["outcome"] = "approved",
            ["verifiedCountry"] = "NG",
            ["fullName"] = "Amara Okafor",
            ["dateOfBirth"] = "1990-04-12",
        });
        var timestamp = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds().ToString();
        using var webhook = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/webhooks/kyc/fake", UriKind.Relative))
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        webhook.Headers.Add("X-Webhook-Timestamp", timestamp);
        webhook.Headers.Add("X-Webhook-Signature", FakeKycProvider.Signature(timestamp, body, WebhookSecret));
        using var webhookResponse = await client.SendAsync(webhook, TestContext.Current.CancellationToken);
        webhookResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        return token;
    }

    private static Guid UserIdFromToken(string token)
    {
        var payload = token.Split('.')[1];
        var padded = payload.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        using var document = JsonDocument.Parse(Convert.FromBase64String(padded));
        return Guid.Parse(document.RootElement.GetProperty("sub").GetString()!);
    }

    private static async Task StartPracticeAsync(HttpClient client, string token)
    {
        using var probe = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/diagnostics/marketdata-scenario", new { scenario = "normal" })
                .Auth(token),
            TestContext.Current.CancellationToken);
        probe.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var start = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/practice/account", new { }).Auth(token),
            TestContext.Current.CancellationToken);
        start.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static async Task<JsonElement> GetActivityAsync(
        HttpClient client, string token, string book, string? query = null)
    {
        var path = $"/api/v1/{book}/activity{query}";
        using var response = await client.SendAsync(
            ComplianceTestUsers.Get(path).Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await DataAsync(response);
    }

    private async Task PlaceOrderAsync(HttpClient client, string token, string amount, string key)
    {
        using var placed = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/practice/orders",
                new { instrumentId = _instrumentId, side = "buy", type = "market", amount },
                key).Auth(token),
            TestContext.Current.CancellationToken);
        placed.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task PostRealAdjustmentAsync(Guid userId, decimal amount, string key)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider
            .GetRequiredService<ILedger>()
            .PostJournalAsync(
                new PostJournalRequest(
                    key,
                    Book.Real,
                    LedgerReasonCodes.Adjustment,
                    "diagnostics",
                    null,
                    [
                        new LedgerLine(LedgerAccounts.UserAvailable(Book.Real, userId), "USD", amount),
                        new LedgerLine(LedgerAccounts.SystemClearing(Book.Real), "USD", -amount),
                    ]),
                TestContext.Current.CancellationToken);
        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
    }

    private async Task SeedFundingDepositAsync(Guid userId, decimal amount, string currency)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FundingDbContext>();
        var now = TimeProvider.System.GetUtcNow();
        db.Deposits.Add(new FundingDeposit
        {
            Id = Guid.CreateVersion7(),
            ProviderKey = "fake",
            ProviderDepositId = $"dep-{Guid.CreateVersion7():N}",
            UserId = userId,
            Currency = currency,
            Amount = amount,
            ProviderFee = 0m,
            PayerVerified = true,
            State = DepositState.Credited,
            Shortfall = 0m,
            CreatedAt = now,
            UpdatedAt = now,
            CreditedAt = now,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Practice_Feed_Merges_Grant_Order_And_Journal()
    {
        var client = Client();
        var token = await PracticeEligibleUserAsync(client);
        await StartPracticeAsync(client, token);
        await PlaceOrderAsync(client, token, "100", $"af-order-{Guid.CreateVersion7():N}");

        using var probe = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/practice/diagnostics/ledger-post",
                new { kind = "debit", asset = "USD", amount = "25" },
                $"af-probe-{Guid.CreateVersion7():N}").Auth(token),
            TestContext.Current.CancellationToken);
        probe.StatusCode.ShouldBe(HttpStatusCode.OK);

        var data = await GetActivityAsync(client, token, "practice");
        var items = data.GetProperty("items").EnumerateArray().ToList();
        items.Count.ShouldBeGreaterThanOrEqualTo(3);

        var types = items.Select(i => i.GetProperty("type").GetString()).ToList();
        types.ShouldContain("trade");
        types.ShouldContain("practice_credit");
        types.ShouldContain("withdrawal");

        var trade = items.Single(i => i.GetProperty("type").GetString() == "trade");
        trade.GetProperty("status").GetString().ShouldBe("completed");
        trade.GetProperty("side").GetString().ShouldBe("buy");
        trade.GetProperty("instrumentId").GetString().ShouldBe(_instrumentId);
        trade.GetProperty("symbol").GetString().ShouldNotBeNullOrEmpty();
        trade.GetProperty("title").GetString().ShouldStartWith("Buy ");
        trade.GetProperty("id").GetString()!.ShouldStartWith("order:");

        var grant = items.Single(i => i.GetProperty("type").GetString() == "practice_credit");
        grant.GetProperty("status").GetString().ShouldBe("completed");
        grant.GetProperty("id").GetString()!.ShouldStartWith("journal:");
        decimal.Parse(grant.GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture)
            .ShouldBeGreaterThan(0m);

        // Newest first by timestamp.
        var ats = items.Select(i => i.GetProperty("at").GetDateTimeOffset()).ToList();
        ats.ShouldBe(ats.OrderByDescending(a => a).ToList());
        data.GetProperty("hasMore").GetBoolean().ShouldBeFalse();
        data.GetProperty("nextCursor").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Practice_Feed_Paginates_Without_Gaps_Or_Duplicates()
    {
        var client = Client();
        var token = await PracticeEligibleUserAsync(client);
        await StartPracticeAsync(client, token);

        for (var index = 0; index < 4; index++)
        {
            await PlaceOrderAsync(client, token, "10", $"af-page-{index}-{Guid.CreateVersion7():N}");
        }

        var seen = new List<string>();
        string? cursor = null;
        var pages = 0;
        while (pages < 10)
        {
            var query = cursor is null ? "?limit=2" : $"?limit=2&cursor={Uri.EscapeDataString(cursor)}";
            var data = await GetActivityAsync(client, token, "practice", query);
            foreach (var item in data.GetProperty("items").EnumerateArray())
            {
                seen.Add(item.GetProperty("id").GetString()!);
            }

            pages++;
            if (!data.GetProperty("hasMore").GetBoolean())
            {
                break;
            }

            cursor = data.GetProperty("nextCursor").GetString();
            cursor.ShouldNotBeNullOrEmpty();
        }

        pages.ShouldBeGreaterThan(1);
        seen.Distinct(StringComparer.Ordinal).Count().ShouldBe(seen.Count);
        seen.Count.ShouldBeGreaterThanOrEqualTo(5);
        seen.ShouldContain(id => id.StartsWith("order:", StringComparison.Ordinal));
        seen.ShouldContain(id => id.StartsWith("journal:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Practice_Feed_Type_Filter_And_Invalid_Filter()
    {
        var client = Client();
        var token = await PracticeEligibleUserAsync(client);
        await StartPracticeAsync(client, token);
        await PlaceOrderAsync(client, token, "50", $"af-filter-{Guid.CreateVersion7():N}");

        var trades = await GetActivityAsync(client, token, "practice", "?type=trade");
        var tradeItems = trades.GetProperty("items").EnumerateArray().ToList();
        tradeItems.ShouldNotBeEmpty();
        tradeItems.ShouldAllBe(i => i.GetProperty("type").GetString() == "trade");

        var credits = await GetActivityAsync(client, token, "practice", "?type=practice_credit");
        var creditItems = credits.GetProperty("items").EnumerateArray().ToList();
        creditItems.ShouldNotBeEmpty();
        creditItems.ShouldAllBe(i => i.GetProperty("type").GetString() == "practice_credit");

        var deposits = await GetActivityAsync(client, token, "practice", "?type=deposit");
        deposits.GetProperty("items").GetArrayLength().ShouldBe(0);

        using var bad = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/practice/activity?type=not_a_type").Auth(token),
            TestContext.Current.CancellationToken);
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var envelope = await ComplianceTestUsers.EnvelopeAsync(bad);
        envelope.GetProperty("error").GetProperty("code").GetString().ShouldBe("validation.failed");

        using var badCursor = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/practice/activity?cursor=!!!not-base64!!!").Auth(token),
            TestContext.Current.CancellationToken);
        badCursor.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Activity_Detail_Returns_Item_And_Related_Or_NotFound()
    {
        var client = Client();
        var token = await PracticeEligibleUserAsync(client);
        await StartPracticeAsync(client, token);
        await PlaceOrderAsync(client, token, "75", $"af-detail-{Guid.CreateVersion7():N}");

        var data = await GetActivityAsync(client, token, "practice");
        var items = data.GetProperty("items").EnumerateArray().ToList();
        var trade = items.Single(i => i.GetProperty("type").GetString() == "trade");
        var tradeId = trade.GetProperty("id").GetString()!;
        var grant = items.Single(i => i.GetProperty("type").GetString() == "practice_credit");
        var grantId = grant.GetProperty("id").GetString()!;

        using var orderDetail = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/practice/activity/{tradeId}").Auth(token),
            TestContext.Current.CancellationToken);
        orderDetail.StatusCode.ShouldBe(HttpStatusCode.OK);
        var orderData = await DataAsync(orderDetail);
        orderData.GetProperty("item").GetProperty("id").GetString().ShouldBe(tradeId);
        var related = orderData.GetProperty("related");
        related.GetProperty("state").GetString().ShouldBe("filled");
        related.GetProperty("side").GetString().ShouldBe("buy");
        related.GetProperty("cashAmount").ValueKind.ShouldBe(JsonValueKind.String);

        using var journalDetail = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/practice/activity/{grantId}").Auth(token),
            TestContext.Current.CancellationToken);
        journalDetail.StatusCode.ShouldBe(HttpStatusCode.OK);
        var journalData = await DataAsync(journalDetail);
        journalData.GetProperty("related").GetProperty("reasonCode").GetString()
            .ShouldBe("practice_credit_grant");
        journalData.GetProperty("related").GetProperty("movements")
            .EnumerateArray().ShouldContain(m => m.GetProperty("assetCode").GetString() == "USD");

        // Another user's order id answers not found, never forbidden.
        var otherToken = await PracticeEligibleUserAsync(client);
        await StartPracticeAsync(client, otherToken);
        await PlaceOrderAsync(client, otherToken, "5", $"af-other-{Guid.CreateVersion7():N}");
        var otherData = await GetActivityAsync(client, otherToken, "practice", "?type=trade");
        var otherTradeId = otherData.GetProperty("items").EnumerateArray()
            .Single().GetProperty("id").GetString()!;

        using var crossUser = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/practice/activity/{otherTradeId}").Auth(token),
            TestContext.Current.CancellationToken);
        crossUser.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var missing = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/practice/activity/order:{Guid.CreateVersion7()}").Auth(token),
            TestContext.Current.CancellationToken);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var malformed = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/practice/activity/not-a-feed-id").Auth(token),
            TestContext.Current.CancellationToken);
        malformed.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Real_Feed_Shows_Funding_Deposit_And_Hides_Probe_Deposit()
    {
        var client = Client();
        var token = await RealEligibleUserAsync(client);
        var userId = UserIdFromToken(token);
        await SeedFundingDepositAsync(userId, 500m, "USD");
        await PostRealAdjustmentAsync(userId, 25m, $"af-adj-{Guid.CreateVersion7():N}");

        // The diagnostic deposit probe posts a deposit-reason journal; the
        // funding entity owns deposit display, so it must not appear.
        string? probeJournalId = null;
        using (var probe = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/diagnostics/ledger-post",
                new { kind = "credit", asset = "USD", amount = "40" },
                $"af-realprobe-{Guid.CreateVersion7():N}").Auth(token),
            TestContext.Current.CancellationToken))
        {
            probe.StatusCode.ShouldBe(HttpStatusCode.OK);
            probeJournalId = (await DataAsync(probe)).GetProperty("journalId").GetString();
        }

        var data = await GetActivityAsync(client, token, "real");
        var items = data.GetProperty("items").EnumerateArray().ToList();
        var dump = string.Join(" | ", items.Select(i =>
            $"{i.GetProperty("id").GetString()}:{i.GetProperty("type").GetString()}:{i.GetProperty("status").GetString()}"));

        items.Any(i => i.GetProperty("type").GetString() == "deposit")
            .ShouldBeTrue($"items: {dump}");
        var deposit = items.Single(i => i.GetProperty("type").GetString() == "deposit");
        deposit.GetProperty("id").GetString()!.ShouldStartWith("deposit:");
        deposit.GetProperty("status").GetString().ShouldBe("completed");
        deposit.GetProperty("currency").GetString().ShouldBe("USD");
        decimal.Parse(deposit.GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture)
            .ShouldBe(500m);

        var adjustment = items.Single(i => i.GetProperty("type").GetString() == "adjustment");
        adjustment.GetProperty("id").GetString()!.ShouldStartWith("journal:");

        items.ShouldNotContain(i => i.GetProperty("id").GetString() == $"journal:{probeJournalId}");
        items.ShouldNotContain(i => i.GetProperty("type").GetString() == "trade");

        // Detail for the funding deposit returns safe fields only.
        var depositId = deposit.GetProperty("id").GetString()!;
        using var detail = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/real/activity/{depositId}").Auth(token),
            TestContext.Current.CancellationToken);
        detail.StatusCode.ShouldBe(HttpStatusCode.OK);
        var detailData = await DataAsync(detail);
        var related = detailData.GetProperty("related");
        related.GetProperty("status").GetString().ShouldBe("completed");
        var relatedJson = related.GetRawText();
        relatedJson.ShouldNotContain("providerDepositId");
        relatedJson.ShouldNotContain("providerKey");
        relatedJson.ShouldNotContain("journalId");
    }

    [Fact]
    public async Task Activity_Empty_Feed_Returns_Empty_List_And_Books_Are_Isolated()
    {
        var client = Client();
        var token = await PracticeEligibleUserAsync(client);

        var practiceData = await GetActivityAsync(client, token, "practice");
        practiceData.GetProperty("items").GetArrayLength().ShouldBe(0);
        practiceData.GetProperty("hasMore").GetBoolean().ShouldBeFalse();
        practiceData.GetProperty("nextCursor").ValueKind.ShouldBe(JsonValueKind.Null);

        // A practice-only user cannot read the real feed at all.
        using var realAttempt = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/real/activity").Auth(token),
            TestContext.Current.CancellationToken);
        realAttempt.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Another user's items never leak into this feed.
        var otherToken = await PracticeEligibleUserAsync(client);
        await StartPracticeAsync(client, otherToken);
        await PlaceOrderAsync(client, otherToken, "30", $"af-iso-{Guid.CreateVersion7():N}");
        var otherData = await GetActivityAsync(client, otherToken, "practice", "?type=trade");
        var otherId = otherData.GetProperty("items").EnumerateArray().Single()
            .GetProperty("id").GetString()!;

        var mine = await GetActivityAsync(client, token, "practice");
        mine.GetProperty("items").EnumerateArray()
            .ShouldNotContain(i => i.GetProperty("id").GetString() == otherId);
    }
}
