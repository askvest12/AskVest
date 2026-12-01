using System.Net;
using System.Text;
using System.Text.Json;
using AskVest.IntegrationTests.Catalog;
using AskVest.IntegrationTests.Compliance;
using AskVest.IntegrationTests.Identity;
using AskVest.IntegrationTests.Infrastructure;
using AskVest.Modules.Catalog.Import.Data;
using AskVest.Modules.Compliance.Providers;
using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.Portfolio.Persistence;
using AskVest.Modules.Portfolio.Persistence.Entities;
using AskVest.Modules.Portfolio.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Portfolio;

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PortfolioSummaryTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string WebhookSecret = "test-kyc-webhook-secret-0123456789abcdef";

    private AuthApiFactory _factory = null!;
    private string _instrumentId = null!;

    public async ValueTask InitializeAsync()
    {
        var suffix = CatalogImportTestData.Suffix();
        _instrumentId = $"instr-sm-{suffix}";

        var settings = new Dictionary<string, string?>(ComplianceTestUsers.Settings())
        {
            ["MarketData:Enabled"] = "true",
            ["MarketData:Provider"] = "fake",
            ["MarketData:PollIntervalSeconds"] = "3600",
            ["MarketData:Fake:Scenario"] = "normal",
            ["MarketData:Fake:Session"] = "regular",
            ["Practice:ResetCooldownHours"] = "0",
            ["Practice:FeeBasisPoints"] = "50",
            ["DisplayFx:Rates:USD_NGN"] = "1600",
        };
        _factory = ComplianceTestUsers.CreateFactory(fixture, settings);
        _factory.CreateClient();

        var chains = new[] { CatalogImportTestData.Chain("eip155:11155111", "enabled") };
        var issuers = new[] { CatalogImportTestData.Issuer("issuer-sm") };
        var instruments = new[]
        {
            CatalogImportTestData.Instrument(_instrumentId, null) with { Symbol = $"SM{suffix[..4]}" },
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
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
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

    private static async Task SeedScenarioAsync(HttpClient client, string token)
    {
        using var probe = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/diagnostics/marketdata-scenario", new { scenario = "normal" })
                .Auth(token),
            TestContext.Current.CancellationToken);
        probe.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private static async Task StartPracticeAsync(HttpClient client, string token)
    {
        using var start = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/practice/account", new { }).Auth(token),
            TestContext.Current.CancellationToken);
        start.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task AddSnapshotAsync(
        Guid userId,
        string kind,
        DateTimeOffset slot,
        decimal totalValue,
        DateTimeOffset? createdAt = null)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortfolioDbContext>();
        db.PortfolioSnapshots.Add(new PortfolioSnapshot
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Book = "practice",
            Kind = kind,
            Slot = slot,
            TotalValue = totalValue,
            CashValue = totalValue,
            HoldingsValue = 0m,
            CreatedAt = createdAt ?? slot,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static DateTimeOffset DayStart(int daysAgo)
        => new(TimeProvider.System.GetUtcNow().UtcDateTime.Date.AddDays(-daysAgo), TimeSpan.Zero);

    [Fact]
    public async Task Summary_Empty_User_Has_Empty_State_And_No_Gain_Figures()
    {
        var client = Client();
        var token = await PracticeEligibleUserAsync(client);

        using var response = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/practice/portfolio/summary").Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = await DataAsync(response);
        data.GetProperty("empty").GetBoolean().ShouldBeTrue();
        decimal.Parse(data.GetProperty("balance").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(0m);
        data.GetProperty("includesCash").GetBoolean().ShouldBeTrue();
        data.GetProperty("todayChange").ValueKind.ShouldBe(JsonValueKind.Null);
        data.GetProperty("flags").EnumerateArray().Select(f => f.GetString()).ShouldContain("no_previous_close");
    }

    [Fact]
    public async Task Summary_Today_Change_Excludes_External_Flows()
    {
        var client = Client();
        var token = await PracticeEligibleUserAsync(client);
        await StartPracticeAsync(client, token);
        var userId = UserIdFromToken(token);

        // The account did not exist yesterday, so the close was zero; the
        // grant and probe credit are today's external flows and must be excluded.
        await AddSnapshotAsync(userId, "eod", DayStart(1), 0m);

        // A 500 credit arrives today; it must not count as a return.
        using var probe = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/practice/diagnostics/ledger-post",
                new { kind = "credit", asset = "USD", amount = "500" },
                $"grant-{Guid.CreateVersion7():N}").Auth(token),
            TestContext.Current.CancellationToken);
        probe.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var response = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/practice/portfolio/summary").Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = await DataAsync(response);
        data.GetProperty("empty").GetBoolean().ShouldBeFalse();
        decimal.Parse(data.GetProperty("balance").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(10500m);
        var change = data.GetProperty("todayChange");
        change.ValueKind.ShouldBe(JsonValueKind.Object);
        decimal.Parse(change.GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(0m);
        decimal.Parse(change.GetProperty("percent").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(0m);
    }

    [Fact]
    public async Task Summary_Buy_Reflects_Cost_Basis_And_Fee_Drag()
    {
        var client = Client();
        var token = await PracticeEligibleUserAsync(client);
        await StartPracticeAsync(client, token);
        await SeedScenarioAsync(client, token);
        var userId = UserIdFromToken(token);
        await AddSnapshotAsync(userId, "eod", DayStart(1), 0m);

        using var buy = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/practice/orders",
                new { instrumentId = _instrumentId, side = "buy", type = "market", amount = "100" },
                $"sum-buy-{Guid.CreateVersion7():N}").Auth(token),
            TestContext.Current.CancellationToken);
        buy.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var response = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/practice/portfolio/summary").Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = await DataAsync(response);
        // Total value drops only by the practice fee; the buy itself is internal.
        var balance = decimal.Parse(data.GetProperty("balance").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
        balance.ShouldBeLessThan(10000m);
        balance.ShouldBeGreaterThan(9900m);
        decimal.Parse(data.GetProperty("totalInvested").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(0m);
        decimal.Parse(data.GetProperty("currentValue").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(0m);
        decimal.Parse(data.GetProperty("cashValue").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBeGreaterThan(0m);
        var change = data.GetProperty("todayChange");
        decimal.Parse(change.GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBeLessThan(0m);
    }

    [Fact]
    public async Task Performance_Ranges_Return_Points_And_Exclude_Flows()
    {
        var client = Client();
        var token = await PracticeEligibleUserAsync(client);
        await StartPracticeAsync(client, token);
        var userId = UserIdFromToken(token);

        for (var daysAgo = 8; daysAgo >= 1; daysAgo--)
        {
            await AddSnapshotAsync(userId, "eod", DayStart(daysAgo), 0m);
        }

        using var probe = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/practice/diagnostics/ledger-post",
                new { kind = "credit", asset = "USD", amount = "500" },
                $"perf-grant-{Guid.CreateVersion7():N}").Auth(token),
            TestContext.Current.CancellationToken);
        probe.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var response = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/practice/portfolio/performance?range=1w").Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = await DataAsync(response);
        data.GetProperty("range").GetString().ShouldBe("1w");
        var points = data.GetProperty("points").EnumerateArray().ToList();
        points.Count.ShouldBeGreaterThanOrEqualTo(6);
        points.Take(points.Count - 1).ShouldAllBe(
            point => decimal.Parse(point.GetProperty("value").GetString()!, System.Globalization.CultureInfo.InvariantCulture) == 0m);
        var change = data.GetProperty("change");
        change.ValueKind.ShouldBe(JsonValueKind.Object);
        // 10500 live minus 0 first point minus the 10500 external flows = 0.
        decimal.Parse(change.GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(0m);
        data.GetProperty("partialHistory").GetBoolean().ShouldBeFalse();
        data.GetProperty("empty").GetBoolean().ShouldBeFalse();

        using var badRange = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/practice/portfolio/performance?range=2y").Auth(token),
            TestContext.Current.CancellationToken);
        badRange.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Snapshot_Job_Captures_Once_Per_Slot()
    {
        var client = Client();
        var token = await PracticeEligibleUserAsync(client);
        await StartPracticeAsync(client, token);
        var userId = UserIdFromToken(token);

        await using var scope = _factory.Services.CreateAsyncScope();
        var job = scope.ServiceProvider.GetRequiredService<PortfolioSnapshotJob>();
        var first = await job.RunCycleAsync(TestContext.Current.CancellationToken);
        first.ShouldBeTrue();
        var second = await job.RunCycleAsync(TestContext.Current.CancellationToken);
        second.ShouldBeTrue();

        await using var check = _factory.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<PortfolioDbContext>();
        var rows = await db.PortfolioSnapshots
            .Where(snapshot => snapshot.UserId == userId && snapshot.Book == "practice")
            .ToListAsync(TestContext.Current.CancellationToken);
        rows.Count(snapshot => snapshot.Kind == "intraday").ShouldBe(1);
        rows.Count(snapshot => snapshot.Kind == "eod").ShouldBeLessThanOrEqualTo(1);
        rows.ShouldAllBe(snapshot => snapshot.TotalValue == 10000m);
    }

    [Fact]
    public async Task Summary_Converts_To_Display_Currency_And_Rejects_Unknown()
    {
        var client = Client();
        var token = await PracticeEligibleUserAsync(client);
        await StartPracticeAsync(client, token);

        using var ngn = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/practice/portfolio/summary?currency=NGN").Auth(token),
            TestContext.Current.CancellationToken);
        ngn.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = await DataAsync(ngn);
        data.GetProperty("currency").GetString().ShouldBe("NGN");
        decimal.Parse(data.GetProperty("balance").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(16000000m);

        using var bad = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/practice/portfolio/summary?currency=XXX").Auth(token),
            TestContext.Current.CancellationToken);
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Practice_And_Real_Summaries_Stay_In_Their_Own_Books()
    {
        var client = Client();
        var token = await RealEligibleUserAsync(client);
        var userId = UserIdFromToken(token);

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var ledger = scope.ServiceProvider.GetRequiredService<ILedger>();
            var registered = await ledger.RegisterAssetAsync("USD", AssetKind.Fiat, 6, TestContext.Current.CancellationToken);
            registered.IsSuccess.ShouldBeTrue(registered.Error?.Message);
            var posted = await ledger.PostJournalAsync(
                new PostJournalRequest(
                    $"real-deposit-{Guid.CreateVersion7():N}",
                    Book.Real,
                    LedgerReasonCodes.Deposit,
                    "funding_deposit",
                    Guid.CreateVersion7(),
                    [
                        new LedgerLine(LedgerAccounts.UserAvailable(Book.Real, userId), "USD", 250m),
                        new LedgerLine(LedgerAccounts.SystemClearing(Book.Real), "USD", -250m),
                    ]),
                TestContext.Current.CancellationToken);
            posted.IsSuccess.ShouldBeTrue(posted.Error?.Message);
        }

        using var real = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/real/portfolio/summary").Auth(token),
            TestContext.Current.CancellationToken);
        real.StatusCode.ShouldBe(HttpStatusCode.OK);
        var realData = await DataAsync(real);
        decimal.Parse(realData.GetProperty("balance").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(250m);
        realData.GetProperty("empty").GetBoolean().ShouldBeFalse();

        using var practice = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/practice/portfolio/summary").Auth(token),
            TestContext.Current.CancellationToken);
        practice.StatusCode.ShouldBe(HttpStatusCode.OK);
        var practiceData = await DataAsync(practice);
        practiceData.GetProperty("empty").GetBoolean().ShouldBeTrue();
        decimal.Parse(practiceData.GetProperty("balance").GetString()!, System.Globalization.CultureInfo.InvariantCulture).ShouldBe(0m);
    }
}
