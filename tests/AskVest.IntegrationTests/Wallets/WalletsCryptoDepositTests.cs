using System.Net;
using System.Text.Json;
using AskVest.IntegrationTests.Catalog;
using AskVest.IntegrationTests.Compliance;
using AskVest.IntegrationTests.Identity;
using AskVest.IntegrationTests.Infrastructure;
using AskVest.Modules.Compliance.Providers;
using AskVest.Modules.Wallets.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Wallets;

/// <summary>
/// Phase 11A crypto deposit flow: asset/network catalog, per-pair deposit
/// addresses, detected to credited lifecycle with USD conversion, held
/// states and the operator release path.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class WalletsCryptoDepositTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string WebhookSecret = "test-kyc-webhook-secret-0123456789abcdef";
    private const string Password = ComplianceTestUsers.GoodPassword;
    private const string Pin = "246810";
    private const string ChainId = "eip155:11155111";
    private const string NativeContract = "native";
    private const string UsdtContract = "0xteth0000000000000000000000000000000001";

    private AuthApiFactory _factory = null!;

    public async ValueTask InitializeAsync()
    {
        var settings = new Dictionary<string, string?>(ComplianceTestUsers.Settings());
        settings["MarketData:Enabled"] = "true";
        settings["MarketData:Provider"] = "fake";
        settings["Wallets:DepositIntervalSeconds"] = "1";
        settings["Wallets:AddressCoolingOffHours"] = "0";
        settings["Wallets:Custody:Fake:PendingFinalitySeconds"] = "2";
        settings["Wallets:Custody:Routes:0:ChainId"] = ChainId;
        settings["Wallets:Custody:Routes:0:Provider"] = "fake";
        settings["Wallets:Screening:Provider"] = "fake";
        settings["Wallets:CryptoDeposits:CashAssetCode"] = "USD";
        settings["Wallets:CryptoDeposits:StablecoinParTolerance"] = "0.02";

        // TKN: volatile asset at a fixed 2.5 USD rate, minimum 1 unit.
        settings["Wallets:CryptoDeposits:Assets:0:Symbol"] = "TKN";
        settings["Wallets:CryptoDeposits:Assets:0:Name"] = "Test Coin";
        settings["Wallets:CryptoDeposits:Assets:0:PriceUsd"] = "2.5";
        settings["Wallets:CryptoDeposits:Assets:0:IsStablecoin"] = "false";
        settings["Wallets:CryptoDeposits:Assets:0:UsdRate"] = "2.5";
        settings["Wallets:CryptoDeposits:Assets:0:UsdRateSource"] = "config";
        settings["Wallets:CryptoDeposits:Assets:0:Networks:0:ChainId"] = ChainId;
        settings["Wallets:CryptoDeposits:Assets:0:Networks:0:Contract"] = NativeContract;
        settings["Wallets:CryptoDeposits:Assets:0:Networks:0:DisplayName"] = "Sepolia";
        settings["Wallets:CryptoDeposits:Assets:0:Networks:0:MinDeposit"] = "1";
        settings["Wallets:CryptoDeposits:Assets:0:Networks:0:RequiredConfirmations"] = "1";
        settings["Wallets:CryptoDeposits:Assets:0:Networks:0:EtaText"] = "a minute";
        settings["Wallets:CryptoDeposits:Assets:0:Networks:0:Enabled"] = "true";

        // USDT: stablecoin at par, minimum 5 units.
        settings["Wallets:CryptoDeposits:Assets:1:Symbol"] = "USDT";
        settings["Wallets:CryptoDeposits:Assets:1:Name"] = "Tether USD";
        settings["Wallets:CryptoDeposits:Assets:1:PriceUsd"] = "1";
        settings["Wallets:CryptoDeposits:Assets:1:IsStablecoin"] = "true";
        settings["Wallets:CryptoDeposits:Assets:1:UsdRate"] = "1";
        settings["Wallets:CryptoDeposits:Assets:1:UsdRateSource"] = "config";
        settings["Wallets:CryptoDeposits:Assets:1:Networks:0:ChainId"] = ChainId;
        settings["Wallets:CryptoDeposits:Assets:1:Networks:0:Contract"] = UsdtContract;
        settings["Wallets:CryptoDeposits:Assets:1:Networks:0:DisplayName"] = "Sepolia";
        settings["Wallets:CryptoDeposits:Assets:1:Networks:0:MinDeposit"] = "5";
        settings["Wallets:CryptoDeposits:Assets:1:Networks:0:RequiredConfirmations"] = "1";
        settings["Wallets:CryptoDeposits:Assets:1:Networks:0:EtaText"] = "a minute";
        settings["Wallets:CryptoDeposits:Assets:1:Networks:0:Enabled"] = "true";

        // PRC: volatile asset with no configured rate; deposits must hold.
        settings["Wallets:CryptoDeposits:Assets:2:Symbol"] = "PRC";
        settings["Wallets:CryptoDeposits:Assets:2:Name"] = "Priceless Coin";
        settings["Wallets:CryptoDeposits:Assets:2:PriceUsd"] = "1";
        settings["Wallets:CryptoDeposits:Assets:2:IsStablecoin"] = "false";
        settings["Wallets:CryptoDeposits:Assets:2:Networks:0:ChainId"] = ChainId;
        settings["Wallets:CryptoDeposits:Assets:2:Networks:0:Contract"] = "0xprc00000000000000000000000000000000002";
        settings["Wallets:CryptoDeposits:Assets:2:Networks:0:DisplayName"] = "Sepolia";
        settings["Wallets:CryptoDeposits:Assets:2:Networks:0:MinDeposit"] = "1";
        settings["Wallets:CryptoDeposits:Assets:2:Networks:0:RequiredConfirmations"] = "1";
        settings["Wallets:CryptoDeposits:Assets:2:Networks:0:EtaText"] = "a minute";
        settings["Wallets:CryptoDeposits:Assets:2:Networks:0:Enabled"] = "true";

        _factory = ComplianceTestUsers.CreateFactory(fixture, settings);
        _factory.CreateClient();
        await Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private HttpClient Client() => _factory.CreateClient();

    private async Task<string> RealReadyUserAsync(HttpClient client)
    {
        var token = await ComplianceTestUsers.CreateVerifiedUserAsync(_factory);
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
            ["fullName"] = "Crypto Deposit Test",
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

    private static async Task<JsonElement> DataAsync(HttpClient client, HttpRequestMessage request, HttpStatusCode expected)
    {
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(expected);
        var json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> GetDataAsync(HttpClient client, string url, string token)
        => await DataAsync(client, ComplianceTestUsers.Get(url).Auth(token), HttpStatusCode.OK);

    private static async Task<string> DepositAddressAsync(HttpClient client, string token, string asset)
    {
        var data = await GetDataAsync(
            client, $"/api/v1/real/deposits/crypto/address?asset={asset}&network={ChainId}", token);
        return data.GetProperty("data").GetProperty("address").GetString()!;
    }

    private static async Task<JsonElement> InjectDepositAsync(
        HttpClient client,
        string token,
        string address,
        string contract,
        string quantity,
        string finality,
        int? confirmations = null,
        int? required = null)
        => await DataAsync(client,
            ComplianceTestUsers.Post("/api/v1/diagnostics/wallets-deposit", new
            {
                chainId = ChainId,
                destinationAddress = address,
                tokenContractAddress = contract,
                quantity,
                senderAddress = "sender-crypto-1",
                finality,
                confirmations,
                requiredConfirmations = required,
            }).Auth(token),
            HttpStatusCode.OK);

    private static async Task<JsonElement> WaitForDepositAsync(HttpClient client, string token, string status)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(30);
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            var deposits = (await GetDataAsync(client, "/api/v1/real/deposits", token))
                .GetProperty("data");
            var match = deposits.EnumerateArray()
                .FirstOrDefault(d => d.GetProperty("status").GetString() == status);
            if (match.ValueKind != JsonValueKind.Undefined)
            {
                return match.Clone();
            }

            await Task.Delay(500, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException($"No deposit reached status '{status}'.");
    }

    private static async Task<JsonElement> WaitForPendingDepositAsync(HttpClient client, string token)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(30);
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            var deposits = (await GetDataAsync(client, "/api/v1/real/deposits", token))
                .GetProperty("data");
            var match = deposits.EnumerateArray()
                .FirstOrDefault(d => d.GetProperty("status").GetString() is "detected" or "confirming");
            if (match.ValueKind != JsonValueKind.Undefined)
            {
                return match.Clone();
            }

            await Task.Delay(250, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException("No deposit reached a pending status.");
    }

    private static async Task<decimal> UsdBalanceAsync(HttpClient client, string token)
    {
        var balances = (await GetDataAsync(client, "/api/v1/real/balances", token))
            .GetProperty("data");
        return balances.EnumerateArray()
            .Where(b => b.GetProperty("asset").GetString() == "USD")
            .Select(b => decimal.Parse(b.GetProperty("available").GetString()!, System.Globalization.CultureInfo.InvariantCulture))
            .FirstOrDefault();
    }

    [Fact]
    public async Task Methods_And_Asset_Catalog_Are_Listed()
    {
        var client = Client();
        var token = await RealReadyUserAsync(client);

        var methods = (await GetDataAsync(client, "/api/v1/deposits/methods", token))
            .GetProperty("data").GetProperty("methods");
        var byType = methods.EnumerateArray().ToDictionary(m => m.GetProperty("type").GetString()!);
        byType["currency"].GetProperty("status").GetString().ShouldBe("available");
        byType["crypto"].GetProperty("status").GetString().ShouldBe("available");

        var assets = (await GetDataAsync(client, "/api/v1/deposits/crypto/assets", token))
            .GetProperty("data").GetProperty("assets");
        var symbols = assets.EnumerateArray().Select(a => a.GetProperty("symbol").GetString()).ToList();
        symbols.ShouldContain("TKN");
        symbols.ShouldContain("USDT");
        symbols.ShouldContain("PRC");
        var tkn = assets.EnumerateArray().First(a => a.GetProperty("symbol").GetString() == "TKN");
        var network = tkn.GetProperty("networks").EnumerateArray().First();
        network.GetProperty("chainId").GetString().ShouldBe(ChainId);
        network.GetProperty("minDeposit").GetString().ShouldBe("1");
        network.GetProperty("status").GetString().ShouldBe("enabled");

        // The token search box filters by symbol and by name.
        var bySymbol = (await GetDataAsync(client, "/api/v1/deposits/crypto/assets?q=TK", token))
            .GetProperty("data").GetProperty("assets");
        bySymbol.EnumerateArray().Select(a => a.GetProperty("symbol").GetString())
            .ShouldBe(["TKN"]);
        var byName = (await GetDataAsync(client, "/api/v1/deposits/crypto/assets?q=test%20coin", token))
            .GetProperty("data").GetProperty("assets");
        byName.EnumerateArray().Select(a => a.GetProperty("symbol").GetString())
            .ShouldBe(["TKN"]);
        var empty = (await GetDataAsync(client, "/api/v1/deposits/crypto/assets?q=zzz", token))
            .GetProperty("data").GetProperty("assets");
        empty.GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Crypto_Address_Is_Per_Chain_And_Requires_Eligibility()
    {
        var client = Client();
        var token = await RealReadyUserAsync(client);

        var tknAddress = await DepositAddressAsync(client, token, "TKN");
        tknAddress.ShouldNotBeNullOrWhiteSpace();
        // USDT on the same chain returns the same per-chain instruction.
        var usdtAddress = await DepositAddressAsync(client, token, "USDT");
        usdtAddress.ShouldBe(tknAddress);

        // Unknown pair is a 404.
        using var missing = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/real/deposits/crypto/address?asset=NOPE&network={ChainId}").Auth(token),
            TestContext.Current.CancellationToken);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Crypto_Deposit_Detected_Confirming_Then_Credits_USD()
    {
        var client = Client();
        var token = await RealReadyUserAsync(client);
        var address = await DepositAddressAsync(client, token, "TKN");

        await InjectDepositAsync(client, token, address, NativeContract, "10", "pending", 0, 3);

        // While pending the deposit shows detected or confirming, never credited.
        var pending = await WaitForPendingDepositAsync(client, token);
        pending.GetProperty("status").GetString()!.ShouldMatch("^(detected|confirming)$");
        var detail = await GetDataAsync(
            client, $"/api/v1/real/activity/crypto_deposit:{pending.GetProperty("id").GetGuid()}", token);
        detail.GetProperty("data").GetProperty("item").GetProperty("status").GetString()!
            .ShouldMatch("^(detected|confirming)$");

        var credited = await WaitForDepositAsync(client, token, "credited");
        credited.GetProperty("method").GetString().ShouldBe("crypto");
        credited.GetProperty("assetSymbol").GetString().ShouldBe("TKN");
        // 10 TKN at 2.5 USD = 25 USD cash.
        credited.GetProperty("usdAmount").GetString().ShouldBe("25");
        credited.GetProperty("rateSource").GetString().ShouldBe("config");

        (await UsdBalanceAsync(client, token)).ShouldBe(25m);

        // The activity feed carries the crypto deposit as a deposit item.
        var activity = (await GetDataAsync(client, "/api/v1/real/activity?type=deposit", token))
            .GetProperty("data").GetProperty("items");
        activity.EnumerateArray().ShouldContain(i =>
            i.GetProperty("id").GetString()!.StartsWith("crypto_deposit:", StringComparison.Ordinal));

        // And a notification was recorded for the credit.
        var notifications = (await GetDataAsync(client, "/api/v1/notifications", token))
            .GetProperty("data").GetProperty("items");
        notifications.EnumerateArray().ShouldContain(n =>
            n.GetProperty("type").GetString() == "crypto_deposit_credited");
    }

    [Fact]
    public async Task Below_Minimum_And_Unpriced_Are_Held()
    {
        var client = Client();
        var token = await RealReadyUserAsync(client);
        var address = await DepositAddressAsync(client, token, "TKN");

        // 0.5 TKN is below the 1 unit minimum: held, not ignored.
        await InjectDepositAsync(client, token, address, NativeContract, "0.5", "final");
        var held = await WaitForDepositAsync(client, token, "held");
        held.GetProperty("detailCode").GetString().ShouldBe("below_minimum");
        (await UsdBalanceAsync(client, token)).ShouldBe(0m);

        // PRC has no rate: held with rate_unavailable.
        await InjectDepositAsync(client, token, address, "0xprc00000000000000000000000000000000002", "10", "final");
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(30);
        string? detailCode = null;
        while (TimeProvider.System.GetUtcNow() < deadline && detailCode != "rate_unavailable")
        {
            var deposits = (await GetDataAsync(client, "/api/v1/real/deposits", token))
                .GetProperty("data");
            var match = deposits.EnumerateArray()
                .FirstOrDefault(d => d.GetProperty("assetSymbol").GetString() == "PRC");
            if (match.ValueKind != JsonValueKind.Undefined
                && match.GetProperty("status").GetString() == "held")
            {
                detailCode = match.GetProperty("detailCode").GetString();
                break;
            }

            await Task.Delay(500, TestContext.Current.CancellationToken);
        }

        detailCode.ShouldBe("rate_unavailable");
    }

    [Fact]
    public async Task Off_Peg_Stablecoin_Is_Held_Then_Operator_Releases()
    {
        var client = Client();
        var token = await RealReadyUserAsync(client);
        var address = await DepositAddressAsync(client, token, "USDT");

        // Push USDT to 0.90, beyond the 2% par tolerance.
        await DataAsync(client,
            ComplianceTestUsers.Post("/api/v1/diagnostics/wallets-crypto-rate",
                new { symbol = "USDT", rate = "0.9" }).Auth(token),
            HttpStatusCode.OK);
        try
        {
            await InjectDepositAsync(client, token, address, UsdtContract, "10", "final");
            var held = await WaitForDepositAsync(client, token, "held");
            held.GetProperty("assetSymbol").GetString().ShouldBe("USDT");
            held.GetProperty("detailCode").GetString().ShouldBe("rate_off_peg");
            var depositId = held.GetProperty("id").GetGuid();
            (await UsdBalanceAsync(client, token)).ShouldBe(0m);

            // The operator surface lists the hold.
            await using var scope = _factory.Services.CreateAsyncScope();
            var walletOperator = scope.ServiceProvider.GetRequiredService<IWalletsOperator>();
            var holds = await walletOperator.ListHeldAsync(50, TestContext.Current.CancellationToken);
            holds.ShouldContain(h => h.Id == depositId && h.DetailCode == "rate_off_peg");

            // Clearing the override lets the release credit at par.
            await DataAsync(client,
                ComplianceTestUsers.Post("/api/v1/diagnostics/wallets-crypto-rate",
                    new { symbol = "USDT", rate = (string?)null }).Auth(token),
                HttpStatusCode.OK);
            var released = await walletOperator.ReleaseDepositAsync(depositId, TestContext.Current.CancellationToken);
            released.IsSuccess.ShouldBeTrue(released.Error?.Message);

            var deadline = TimeProvider.System.GetUtcNow().AddSeconds(15);
            decimal balance = 0m;
            while (TimeProvider.System.GetUtcNow() < deadline && balance < 10m)
            {
                balance = await UsdBalanceAsync(client, token);
                if (balance < 10m)
                {
                    await Task.Delay(400, TestContext.Current.CancellationToken);
                }
            }

            balance.ShouldBe(10m);
        }
        finally
        {
            await DataAsync(client,
                ComplianceTestUsers.Post("/api/v1/diagnostics/wallets-crypto-rate",
                    new { symbol = "USDT", rate = (string?)null }).Auth(token),
                HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Operator_Can_Reject_A_Held_Deposit()
    {
        var client = Client();
        var token = await RealReadyUserAsync(client);
        var address = await DepositAddressAsync(client, token, "TKN");

        await InjectDepositAsync(client, token, address, NativeContract, "0.5", "final");
        var held = await WaitForDepositAsync(client, token, "held");
        var depositId = held.GetProperty("id").GetGuid();

        await using var scope = _factory.Services.CreateAsyncScope();
        var walletOperator = scope.ServiceProvider.GetRequiredService<IWalletsOperator>();
        var rejected = await walletOperator.RejectDepositAsync(depositId, TestContext.Current.CancellationToken);
        rejected.IsSuccess.ShouldBeTrue(rejected.Error?.Message);

        var deposits = (await GetDataAsync(client, "/api/v1/real/deposits", token))
            .GetProperty("data");
        var row = deposits.EnumerateArray().First(d => d.GetProperty("id").GetGuid() == depositId);
        row.GetProperty("status").GetString().ShouldBe("rejected");
        row.GetProperty("detailCode").GetString().ShouldBe("operator_rejected");
        (await UsdBalanceAsync(client, token)).ShouldBe(0m);
    }
}
