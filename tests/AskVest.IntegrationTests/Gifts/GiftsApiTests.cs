using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AskVest.IntegrationTests.Catalog;
using AskVest.IntegrationTests.Compliance;
using AskVest.IntegrationTests.Identity;
using AskVest.IntegrationTests.Infrastructure;
using AskVest.Modules.Catalog.Import.Data;
using AskVest.Modules.Compliance.Providers;
using AskVest.Modules.Gifts.Services;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Gifts;

[Collection(PostgresCollectionDefinition.Name)]
public sealed class GiftsApiTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string WebhookSecret = "test-kyc-webhook-secret-0123456789abcdef";
    private const string Password = ComplianceTestUsers.GoodPassword;
    private const string Pin = "246810";
    private const string GatewayKey = "gw-gifts-test";

    private AuthApiFactory _factory = null!;
    private string _assetCode = null!;
    private Guid _tokenId;

    public async ValueTask InitializeAsync()
    {
        var settings = new Dictionary<string, string?>(ComplianceTestUsers.Settings())
        {
            ["Gifts:ClaimMaxAttempts"] = "3",
            ["Gifts:ExpiryDays"] = "30",
        };
        _factory = ComplianceTestUsers.CreateFactory(fixture, settings);
        _factory.CreateClient();

        var suffix = CatalogImportTestData.Suffix();
        _assetCode = $"TST{suffix}".ToUpperInvariant();
        var symbol = $"G{suffix}".ToUpperInvariant()[..8];
        var token = CatalogImportTestData.Token(
            issuerId: "issuer-gifts",
            address: $"0x{suffix}{new string('c', 32)}",
            assetCode: _assetCode,
            gatewayKey: GatewayKey,
            countries: ["NG"])
            with { Symbol = symbol };
        var instrument = CatalogImportTestData.Instrument("instr-gifts", [token]) with
        {
            Symbol = symbol,
            ListingExchange = "NMS",
        };
        var imported = await CatalogImportTestData.ImportFolderAsync(
            fixture,
            [CatalogImportTestData.Chain()],
            [CatalogImportTestData.Issuer("issuer-gifts")],
            [instrument],
            TestContext.Current.CancellationToken);
        imported.IsSuccess.ShouldBeTrue(imported.Error?.Message);
        _tokenId = await TokenIdAsync(_assetCode);
        await Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private HttpClient Client() => _factory.CreateClient();

    private async Task<Guid> TokenIdAsync(string assetCode)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT id FROM catalog.tokens WHERE ledger_asset_code = @code", connection);
        command.Parameters.AddWithValue("code", assetCode);
        var value = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
        value.ShouldNotBeNull($"no catalog token with asset code '{assetCode}'");
        return (Guid)value!;
    }

    private async Task<(string Token, string Email)> CreateUserAsync()
    {
        var email = $"gifts-{Guid.CreateVersion7():N}@example.com";
        var client = Client();
        using var signUp = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/auth/sign-up", new { email, password = Password }),
            TestContext.Current.CancellationToken);
        signUp.StatusCode.ShouldBe(HttpStatusCode.OK);

        var code = await ComplianceTestUsers.WaitForCodeAsync(_factory, email);
        using var verify = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/auth/verify-email", new { email, code }),
            TestContext.Current.CancellationToken);
        verify.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var login = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/auth/login", new
            {
                email,
                password = Password,
                device = new { installationId = $"dev-{Guid.CreateVersion7():N}", platform = "android", deviceName = "Test", appVersion = "1.0.0" },
            }),
            TestContext.Current.CancellationToken);
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await login.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return (json.GetProperty("data").GetProperty("accessToken").GetString()!, email);
    }

    private static async Task<string> MakeRealReadyAsync(HttpClient client, string token)
    {
        await ComplianceTestUsers.AcceptDocumentsAsync(client, token, ComplianceTestUsers.AllDocuments);
        await ComplianceTestUsers.SetCountryAsync(client, token, "NG");

        using var start = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/compliance/kyc/start", new { }).Auth(token),
            TestContext.Current.CancellationToken);
        start.StatusCode.ShouldBe(HttpStatusCode.OK);
        var reference = (await ComplianceTestUsers.DataAsync(start))
            .GetProperty("providerReference").GetString()!;

        var body = JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["eventId"] = $"evt-{Guid.CreateVersion7():N}",
            ["providerReference"] = reference,
            ["outcome"] = "approved",
            ["verifiedCountry"] = "NG",
            ["fullName"] = "Gifts Test",
            ["dateOfBirth"] = "1990-04-12",
        });
        var timestamp = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds().ToString();
        var webhook = new HttpRequestMessage(
            HttpMethod.Post, new Uri("/api/v1/webhooks/kyc/fake", UriKind.Relative))
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        webhook.Headers.Add("X-Webhook-Timestamp", timestamp);
        webhook.Headers.Add("X-Webhook-Signature", FakeKycProvider.Signature(timestamp, body, WebhookSecret));
        using var webhookResponse = await client.SendAsync(webhook, TestContext.Current.CancellationToken);
        webhookResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var pin = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/account/pin", new { password = Password, pin = Pin }).Auth(token),
            TestContext.Current.CancellationToken);
        pin.StatusCode.ShouldBe(HttpStatusCode.OK);
        return token;
    }

    private async Task<string> FundedSenderAsync(HttpClient client, string amount = "100")
    {
        var (token, _) = await CreateUserAsync();
        await MakeRealReadyAsync(client, token);
        using var fund = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/diagnostics/ledger-post",
                new { kind = "credit", asset = "USD", amount }).Auth(token),
            TestContext.Current.CancellationToken);
        fund.StatusCode.ShouldBe(HttpStatusCode.OK);
        return token;
    }

    private async Task<(string Token, string Email)> RecipientAsync(HttpClient client)
    {
        var (token, email) = await CreateUserAsync();
        await MakeRealReadyAsync(client, token);
        return (token, email);
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
        => await ComplianceTestUsers.DataAsync(response);

    private static async Task<decimal> BalanceAsync(HttpClient client, string token, string asset, string property)
    {
        var response = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/real/balances").Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var balances = await DataAsync(response);
        return balances.EnumerateArray()
            .Where(b => b.GetProperty("asset").GetString() == asset)
            .Select(b => decimal.Parse(b.GetProperty(property).GetString()!, System.Globalization.CultureInfo.InvariantCulture))
            .FirstOrDefault();
    }

    private static async Task<string> CreateGiftAsync(
        HttpClient client, string token, object body, string? key = null)
    {
        var response = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts", body, key).Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var data = await DataAsync(response);
        return data.GetProperty("claimCode").GetString()!;
    }

    [Fact]
    public async Task Cash_Gift_Create_List_Matches_And_Holds_Funds()
    {
        var client = Client();
        var sender = await FundedSenderAsync(client, "100");
        var (_, recipientEmail) = await RecipientAsync(client);

        var before = await BalanceAsync(client, sender, "USD", "available");
        var key = $"gift-{Guid.CreateVersion7():N}";
        var response = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts", new
            {
                kind = "cash",
                assetCode = "USD",
                amount = "25.50",
                recipientEmail,
                message = "happy birthday",
            }, key).Auth(sender),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var data = await DataAsync(response);
        var claimCode = data.GetProperty("claimCode").GetString()!;
        claimCode.Length.ShouldBe(32);
        var giftId = data.GetProperty("id").GetGuid();
        data.GetProperty("status").GetString().ShouldBe("pending");
        data.GetProperty("direction").GetString().ShouldBe("sent");

        var after = await BalanceAsync(client, sender, "USD", "available");
        after.ShouldBe(before - 25.50m);
        (await BalanceAsync(client, sender, "USD", "held")).ShouldBe(25.50m);

        var replay = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts", new
            {
                kind = "cash",
                assetCode = "USD",
                amount = "25.50",
                recipientEmail,
            }, key).Auth(sender),
            TestContext.Current.CancellationToken);
        replay.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var list = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/real/gifts").Auth(sender),
            TestContext.Current.CancellationToken);
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        var items = (await DataAsync(list)).EnumerateArray().ToList();
        items.ShouldContain(item => item.GetProperty("id").GetGuid() == giftId
            && item.GetProperty("status").GetString() == "pending");

        var notifications = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/notifications").Auth(sender),
            TestContext.Current.CancellationToken);
        var feed = await DataAsync(notifications);
        feed.GetProperty("items").EnumerateArray()
            .ShouldNotContain(item => item.GetProperty("type").GetString() == "gift_sent");
    }

    [Fact]
    public async Task Claim_Moves_Value_To_Recipient_And_Notifies_Sender()
    {
        var client = Client();
        var sender = await FundedSenderAsync(client, "100");
        var (recipient, recipientEmail) = await RecipientAsync(client);

        var claimCode = await CreateGiftAsync(client, sender, new
        {
            kind = "cash",
            assetCode = "USD",
            amount = "40",
            recipientEmail,
        });

        var claim = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts/claim", new { claimCode }).Auth(recipient),
            TestContext.Current.CancellationToken);
        claim.StatusCode.ShouldBe(HttpStatusCode.OK);
        var claimed = await DataAsync(claim);
        claimed.GetProperty("status").GetString().ShouldBe("claimed");
        claimed.GetProperty("direction").GetString().ShouldBe("received");

        (await BalanceAsync(client, sender, "USD", "held")).ShouldBe(0m);
        (await BalanceAsync(client, recipient, "USD", "available")).ShouldBe(40m);

        var senderNotifications = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/notifications").Auth(sender),
            TestContext.Current.CancellationToken);
        (await DataAsync(senderNotifications)).GetProperty("items").EnumerateArray()
            .ShouldContain(item => item.GetProperty("type").GetString() == "gift_claimed");

        var recipientNotifications = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/notifications").Auth(recipient),
            TestContext.Current.CancellationToken);
        (await DataAsync(recipientNotifications)).GetProperty("items").EnumerateArray()
            .ShouldContain(item => item.GetProperty("type").GetString() == "gift_sent");

        var reclaim = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts/claim", new { claimCode }).Auth(recipient),
            TestContext.Current.CancellationToken);
        reclaim.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Wrong_Recipient_And_Sender_Self_Claim_Are_Rejected()
    {
        var client = Client();
        var sender = await FundedSenderAsync(client, "100");
        var (recipient, recipientEmail) = await RecipientAsync(client);
        var (stranger, _) = await RecipientAsync(client);

        var claimCode = await CreateGiftAsync(client, sender, new
        {
            kind = "cash",
            assetCode = "USD",
            amount = "10",
            recipientEmail,
        });

        var strangerClaim = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts/claim", new { claimCode }).Auth(stranger),
            TestContext.Current.CancellationToken);
        strangerClaim.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var selfClaim = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts/claim", new { claimCode }).Auth(sender),
            TestContext.Current.CancellationToken);
        selfClaim.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var badCode = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts/claim", new { claimCode = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" }).Auth(recipient),
            TestContext.Current.CancellationToken);
        badCode.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var realClaim = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts/claim", new { claimCode }).Auth(recipient),
            TestContext.Current.CancellationToken);
        realClaim.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Claim_Attempts_Lock_Out_After_Max()
    {
        var client = Client();
        var sender = await FundedSenderAsync(client, "100");
        var (recipient, recipientEmail) = await RecipientAsync(client);
        var (stranger, _) = await RecipientAsync(client);

        var claimCode = await CreateGiftAsync(client, sender, new
        {
            kind = "cash",
            assetCode = "USD",
            amount = "10",
            recipientEmail,
        });

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var response = await client.SendAsync(
                ComplianceTestUsers.Post("/api/v1/real/gifts/claim", new { claimCode }).Auth(stranger),
                TestContext.Current.CancellationToken);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        var locked = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts/claim", new { claimCode }).Auth(recipient),
            TestContext.Current.CancellationToken);
        locked.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        var envelope = await ComplianceTestUsers.EnvelopeAsync(locked);
        envelope.GetProperty("error").GetProperty("code").GetString().ShouldBe("gift.claim_locked");
    }

    [Fact]
    public async Task Cancel_Releases_Hold_And_Notifies_Recipient()
    {
        var client = Client();
        var sender = await FundedSenderAsync(client, "100");
        var (recipient, recipientEmail) = await RecipientAsync(client);

        var create = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts", new
            {
                kind = "cash",
                assetCode = "USD",
                amount = "15",
                recipientEmail,
            }).Auth(sender),
            TestContext.Current.CancellationToken);
        create.StatusCode.ShouldBe(HttpStatusCode.Created);
        var created = await DataAsync(create);
        var giftId = created.GetProperty("id").GetGuid();
        var claimCode = created.GetProperty("claimCode").GetString()!;

        var cancel = await client.SendAsync(
            ComplianceTestUsers.Post($"/api/v1/real/gifts/{giftId}/cancel", new { }).Auth(sender),
            TestContext.Current.CancellationToken);
        cancel.StatusCode.ShouldBe(HttpStatusCode.OK);

        (await BalanceAsync(client, sender, "USD", "available")).ShouldBe(100m);
        (await BalanceAsync(client, sender, "USD", "held")).ShouldBe(0m);

        var recipientNotifications = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/notifications").Auth(recipient),
            TestContext.Current.CancellationToken);
        (await DataAsync(recipientNotifications)).GetProperty("items").EnumerateArray()
            .ShouldContain(item => item.GetProperty("type").GetString() == "gift_cancelled");

        var claim = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts/claim", new { claimCode }).Auth(recipient),
            TestContext.Current.CancellationToken);
        claim.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Expired_Gift_Releases_Value_Back_To_Sender()
    {
        var client = Client();
        var sender = await FundedSenderAsync(client, "100");
        var (_, recipientEmail) = await RecipientAsync(client);

        var create = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts", new
            {
                kind = "cash",
                assetCode = "USD",
                amount = "20",
                recipientEmail,
            }).Auth(sender),
            TestContext.Current.CancellationToken);
        create.StatusCode.ShouldBe(HttpStatusCode.Created);
        var giftId = (await DataAsync(create)).GetProperty("id").GetGuid();

        await using (var connection = new NpgsqlConnection(fixture.OwnerConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand(
                "UPDATE gifts.gifts SET expires_at = now() - interval '1 hour' WHERE id = @id", connection);
            command.Parameters.AddWithValue("id", giftId);
            (await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        }

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<GiftService>();
            (await service.ExpireDueAsync(TestContext.Current.CancellationToken))
                .ShouldBeGreaterThanOrEqualTo(1);
        }

        (await BalanceAsync(client, sender, "USD", "available")).ShouldBe(100m);
        (await BalanceAsync(client, sender, "USD", "held")).ShouldBe(0m);

        var senderNotifications = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/notifications").Auth(sender),
            TestContext.Current.CancellationToken);
        (await DataAsync(senderNotifications)).GetProperty("items").EnumerateArray()
            .ShouldContain(item => item.GetProperty("type").GetString() == "gift_expired");
    }

    [Fact]
    public async Task Token_Gift_Holds_And_Claims_Token_Units()
    {
        var client = Client();
        var sender = await FundedSenderAsync(client, "100");
        var (recipient, recipientEmail) = await RecipientAsync(client);

        var fund = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/diagnostics/ledger-post",
                new { kind = "credit", asset = _assetCode, amount = "7" }).Auth(sender),
            TestContext.Current.CancellationToken);
        fund.StatusCode.ShouldBe(HttpStatusCode.OK);

        var claimCode = await CreateGiftAsync(client, sender, new
        {
            kind = "token",
            tokenId = _tokenId,
            amount = "3",
            recipientEmail,
        });

        (await BalanceAsync(client, sender, _assetCode, "held")).ShouldBe(3m);

        var claim = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts/claim", new { claimCode }).Auth(recipient),
            TestContext.Current.CancellationToken);
        claim.StatusCode.ShouldBe(HttpStatusCode.OK);

        (await BalanceAsync(client, sender, _assetCode, "held")).ShouldBe(0m);
        (await BalanceAsync(client, sender, _assetCode, "available")).ShouldBe(4m);
        (await BalanceAsync(client, recipient, _assetCode, "available")).ShouldBe(3m);
    }

    [Fact]
    public async Task Activity_Feed_Shows_Gift_For_Both_Parties()
    {
        var client = Client();
        var sender = await FundedSenderAsync(client, "100");
        var (recipient, recipientEmail) = await RecipientAsync(client);

        var claimCode = await CreateGiftAsync(client, sender, new
        {
            kind = "cash",
            assetCode = "USD",
            amount = "12",
            recipientEmail,
        });
        await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/real/gifts/claim", new { claimCode }).Auth(recipient),
            TestContext.Current.CancellationToken);

        var senderFeed = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/real/activity?type=gift").Auth(sender),
            TestContext.Current.CancellationToken);
        senderFeed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var senderItems = (await DataAsync(senderFeed)).GetProperty("items").EnumerateArray().ToList();
        senderItems.ShouldContain(item => item.GetProperty("type").GetString() == "gift"
            && item.GetProperty("side").GetString() == "sent"
            && item.GetProperty("status").GetString() == "completed");

        var recipientFeed = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/real/activity?type=gift").Auth(recipient),
            TestContext.Current.CancellationToken);
        var recipientItems = (await DataAsync(recipientFeed)).GetProperty("items").EnumerateArray().ToList();
        recipientItems.ShouldContain(item => item.GetProperty("type").GetString() == "gift"
            && item.GetProperty("side").GetString() == "received");

        var feedId = senderItems.First(item => item.GetProperty("type").GetString() == "gift")
            .GetProperty("id").GetString()!;
        var detail = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/real/activity/{feedId}").Auth(sender),
            TestContext.Current.CancellationToken);
        detail.StatusCode.ShouldBe(HttpStatusCode.OK);

        var strangerFeed = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/real/activity/{feedId}").Auth(await FundedSenderAsync(client)),
            TestContext.Current.CancellationToken);
        strangerFeed.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
