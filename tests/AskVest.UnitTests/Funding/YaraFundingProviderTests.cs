using System.Net;
using System.Text;
using System.Text.Json;
using AskVest.Modules.Funding.Providers;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests.Funding;

public sealed class YaraFundingProviderTests
{
    private const string Secret = "yara-webhook-secret-with-32-plus-bytes";
    private const string ApiKey = "yara-api-key-0123456789abcdef";
    private const string WalletId = "7f7c6713-3fdc-43fb-a9e7-d3c364e7c763";
    private const string RecipientId = "3bf24579-a35a-4ba9-a936-5df9c1d809f9";

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();

        public List<HttpRequestMessage> Requests { get; } = [];

        public List<string> Bodies { get; } = [];

        public void Enqueue(HttpStatusCode status, string json)
            => _responses.Enqueue(_ => new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });

        public void Enqueue(Func<HttpRequestMessage, HttpResponseMessage> responder)
            => _responses.Enqueue(responder);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken));
            if (_responses.Count == 0)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                {
                    Content = new StringContent("{\"error\":\"unexpected_call\"}", Encoding.UTF8, "application/json"),
                };
            }

            return _responses.Dequeue()(request);
        }
    }

    private static (YaraFundingProvider Provider, StubHandler Handler) Provider()
    {
        var handler = new StubHandler();
        var http = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api.yara.test"),
        };
        return (new YaraFundingProvider(http, "yara", ApiKey, new Uri("https://api.yara.test"), Secret), handler);
    }

    private static string Envelope(string dataJson)
        => $"{{\"data\":{dataJson},\"error\":\"\",\"message\":\"ok\",\"status\":\"success\"}}";

    private static string PageJson(string itemsJson, int page, int totalPages)
        => Envelope($"{{\"items\":[{itemsJson}],\"limit\":200,\"page\":{page},\"total\":1,\"total_pages\":{totalPages}}}");

    private static string WalletJson(string label, string id = WalletId)
        => $"{{\"id\":\"{id}\",\"label\":\"{label}\",\"status\":\"ACTIVE\",\"destinations\":[{{\"id\":\"d1\",\"chain\":\"BASE\",\"address\":\"0xabc\",\"status\":\"ACTIVE\"}}]}}";

    private static string DepositJson(string id, string status = "CONFIRMED")
        => $"{{\"id\":\"{id}\",\"wallet_id\":\"{WalletId}\",\"asset\":\"USDC\",\"chain\":\"BASE\","
            + "\"amount\":\"100.000000\",\"amount_usd\":\"100.000000\",\"fee_usd\":\"0.500000\","
            + "\"net_amount_usd\":\"99.500000\",\"status\":\"" + status + "\","
            + "\"tx_hash\":\"0xabc\",\"from_address\":\"0xdef\",\"to_address\":\"0x123\","
            + "\"created_at\":\"2026-06-16T03:00:00Z\"}";

    private static string Sign(string body)
        => Convert.ToHexString(
            System.Security.Cryptography.HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(body)))
            .ToLowerInvariant();

    [Fact]
    public async Task Instruction_Returns_Existing_Wallet_By_Label()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, PageJson(WalletJson("askvest:user-1"), 1, 1));

        var result = await provider.GetOrCreateInstructionAsync(
            "user-1", "USD", TestContext.Current.CancellationToken);

        result.ProviderReference.ShouldBe(WalletId);
        result.InstructionJson.ShouldContain("\"walletId\":\"" + WalletId + "\"");
        result.InstructionJson.ShouldContain("BASE");
        handler.Requests.ShouldHaveSingleItem().RequestUri!.ToString()
            .ShouldBe("https://api.yara.test/v1/wallets?limit=200&page=1");
    }

    [Fact]
    public async Task Instruction_Creates_Wallet_When_Missing_With_Idempotency_Key()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, PageJson("", 1, 1));
        handler.Enqueue(HttpStatusCode.OK, Envelope(WalletJson("askvest:user-2")));

        var result = await provider.GetOrCreateInstructionAsync(
            "user-2", "USD", TestContext.Current.CancellationToken);

        result.ProviderReference.ShouldBe(WalletId);
        handler.Requests.Count.ShouldBe(2);
        var create = handler.Requests[1];
        create.Method.ShouldBe(HttpMethod.Post);
        create.Headers.GetValues("X-Idempotency-Key").ShouldHaveSingleItem()
            .ShouldBe("wallet:user-2");
        handler.Bodies[1].ShouldContain("askvest:user-2");
        create.Headers.GetValues("x-yara-api-key").ShouldHaveSingleItem().ShouldBe(ApiKey);
    }

    [Fact]
    public async Task Instruction_Rejects_Non_Usd_Currency()
    {
        var (provider, _) = Provider();
        var error = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.GetOrCreateInstructionAsync("user-1", "NGN", TestContext.Current.CancellationToken));
        error.Kind.ShouldBe(FundingProviderFailureKind.NotFound);
        error.ReasonCode.ShouldBe("currency_unsupported");
    }

    [Fact]
    public async Task Deposits_Map_Fields_And_Page_Cursor()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, PageJson(DepositJson("dep-1"), 1, 2));

        var page = await provider.ListDepositsAsync(null, 50, TestContext.Current.CancellationToken);

        page.Items.ShouldHaveSingleItem();
        var deposit = page.Items[0];
        deposit.ProviderDepositId.ShouldBe("dep-1");
        deposit.AccountReference.ShouldBe(WalletId);
        deposit.Currency.ShouldBe("USD");
        deposit.Amount.ShouldBe(99.500000m);
        deposit.ProviderFee.ShouldBe(0.500000m);
        deposit.PayerVerified.ShouldBeTrue();
        deposit.State.ShouldBe(FundingDepositReportState.Completed);
        deposit.ObservedAt.ShouldBe(new DateTimeOffset(2026, 6, 16, 3, 0, 0, TimeSpan.Zero));
        page.NextCursor.ShouldBe("2");
        handler.Requests[0].RequestUri!.ToString()
            .ShouldBe("https://api.yara.test/v1/deposits?limit=50&page=1");
    }

    [Fact]
    public async Task Deposits_Last_Page_Has_No_Cursor_And_Pending_Status_Maps()
    {
        var (provider, _) = Provider();
        var (provider2, handler2) = Provider();
        handler2.Enqueue(HttpStatusCode.OK, PageJson(DepositJson("dep-2", "PENDING"), 2, 2));

        var page = await provider2.ListDepositsAsync("2", 50, TestContext.Current.CancellationToken);

        page.NextCursor.ShouldBeNull();
        page.Items[0].State.ShouldBe(FundingDepositReportState.Pending);
        _ = provider;
    }

    [Fact]
    public async Task Beneficiary_Requires_Recipient_Id()
    {
        var (provider, _) = Provider();

        var ok = await provider.AddBeneficiaryAsync(
            "user-1", "USD",
            new Dictionary<string, string> { ["recipientId"] = RecipientId },
            TestContext.Current.CancellationToken);
        ok.ProviderReference.ShouldBe(RecipientId);
        ok.NameMatch.ShouldBeTrue();

        var error = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.AddBeneficiaryAsync(
                "user-1", "USD",
                new Dictionary<string, string> { ["accountNumber"] = "0123" },
                TestContext.Current.CancellationToken));
        error.Kind.ShouldBe(FundingProviderFailureKind.Rejected);
        error.ReasonCode.ShouldBe("recipient_id_invalid");
    }

    [Fact]
    public async Task Payout_Quotes_Then_Transfers_With_Idempotency()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.Created, Envelope("{\"id\":\"quote-1\",\"status\":\"ACTIVE\"}"));
        handler.Enqueue(HttpStatusCode.Accepted, Envelope("{\"id\":\"transfer-1\",\"reference\":\"key-1\",\"status\":\"RESERVED\"}"));

        await provider.RequestPayoutAsync(
            "key-1", RecipientId, "USD", 100.50m, TestContext.Current.CancellationToken);

        handler.Requests.Count.ShouldBe(2);
        handler.Requests[0].RequestUri!.ToString().ShouldBe("https://api.yara.test/v1/transfers/quotes");
        handler.Requests[0].Headers.GetValues("X-Idempotency-Key").ShouldHaveSingleItem()
            .ShouldBe("key-1:quote");
        handler.Bodies[0].ShouldContain("\"recipient_id\":\"" + RecipientId + "\"");
        handler.Bodies[0].ShouldContain("\"method\":\"BALANCE\"");
        handler.Bodies[0].ShouldContain("\"value\":\"100.50\"");
        handler.Requests[1].RequestUri!.ToString().ShouldBe("https://api.yara.test/v1/transfers");
        handler.Requests[1].Headers.GetValues("X-Idempotency-Key").ShouldHaveSingleItem().ShouldBe("key-1");
        handler.Bodies[1].ShouldContain("\"quote_id\":\"quote-1\"");
        handler.Bodies[1].ShouldContain("\"reference\":\"key-1\"");
    }

    [Fact]
    public async Task Payout_Rejects_Non_Usd_And_Bad_Recipient()
    {
        var (provider, _) = Provider();

        var currency = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.RequestPayoutAsync("k", RecipientId, "NGN", 10m, TestContext.Current.CancellationToken));
        currency.ReasonCode.ShouldBe("currency_unsupported");

        var recipient = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.RequestPayoutAsync("k", "not-a-guid", "USD", 10m, TestContext.Current.CancellationToken));
        recipient.ReasonCode.ShouldBe("recipient_invalid");
    }

    [Fact]
    public async Task Payout_Status_Finds_Transfer_By_Reference()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, PageJson(
            "{\"id\":\"t1\",\"reference\":\"other\",\"status\":\"RESERVED\"},"
            + "{\"id\":\"t2\",\"reference\":\"key-9\",\"status\":\"SUCCEEDED\"}",
            1, 1));

        var status = await provider.GetPayoutStatusAsync("key-9", TestContext.Current.CancellationToken);

        status.State.ShouldBe(FundingPayoutReportState.Completed);
        status.DetailCode.ShouldBe("SUCCEEDED");
    }

    [Fact]
    public async Task Payout_Status_NotFound_After_Scan_And_Failed_Maps()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, PageJson("{\"id\":\"t1\",\"reference\":\"x\",\"status\":\"RESERVED\"}", 1, 1));
        var missing = await provider.GetPayoutStatusAsync("key-9", TestContext.Current.CancellationToken);
        missing.State.ShouldBe(FundingPayoutReportState.NotFound);

        var (provider2, handler2) = Provider();
        handler2.Enqueue(HttpStatusCode.OK, PageJson(
            "{\"id\":\"t2\",\"reference\":\"key-9\",\"status\":\"FAILED\"}", 1, 1));
        var failed = await provider2.GetPayoutStatusAsync("key-9", TestContext.Current.CancellationToken);
        failed.State.ShouldBe(FundingPayoutReportState.Failed);
    }

    [Fact]
    public async Task Settlement_Balance_Reads_Merchant_Usd()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, Envelope(
            "{\"available\":\"1250.500000\",\"currency\":\"USD\",\"reserved\":\"100.000000\",\"pending_deposits\":\"25.000000\"}"));

        var balance = await provider.GetSettlementBalanceAsync("USD", TestContext.Current.CancellationToken);

        balance.ShouldBe(1250.500000m);
        handler.Requests[0].RequestUri!.ToString().ShouldBe("https://api.yara.test/v1/balance");

        var error = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.GetSettlementBalanceAsync("NGN", TestContext.Current.CancellationToken));
        error.ReasonCode.ShouldBe("currency_unsupported");
    }

    [Fact]
    public async Task Http_Errors_Map_To_Provider_Kinds()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.TooManyRequests, "{\"error\":\"rate_limited\",\"message\":\"slow down\"}");
        var rateLimited = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.GetSettlementBalanceAsync("USD", TestContext.Current.CancellationToken));
        rateLimited.Kind.ShouldBe(FundingProviderFailureKind.RateLimited);

        var (provider2, handler2) = Provider();
        handler2.Enqueue(HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"recipient_not_found\",\"message\":\"no\"}}");
        var rejected = await Should.ThrowAsync<FundingProviderException>(() =>
            provider2.GetSettlementBalanceAsync("USD", TestContext.Current.CancellationToken));
        rejected.Kind.ShouldBe(FundingProviderFailureKind.Rejected);
        rejected.ReasonCode.ShouldBe("recipient_not_found");

        var (provider3, handler3) = Provider();
        handler3.Enqueue(HttpStatusCode.Unauthorized, "{}");
        var auth = await Should.ThrowAsync<FundingProviderException>(() =>
            provider3.GetSettlementBalanceAsync("USD", TestContext.Current.CancellationToken));
        auth.Kind.ShouldBe(FundingProviderFailureKind.Authentication);
    }

    [Fact]
    public void Webhook_Deposit_Confirmed_Parses()
    {
        var (provider, _) = Provider();
        var body = """
            {"id":"evt-1","event":"deposit.confirmed","data":{"deposit_id":"dep-9","wallet_id":"wallet-9","asset":"USDC","chain":"BASE","amount":"50.000000","amount_usd":"50.000000","fee_usd":"0.000000","net_amount_usd":"50.000000","status":"CONFIRMED","tx_hash":"0xabc","to_address":"0x123"},"created_at":"2026-06-16T03:00:00Z"}
            """;

        var result = provider.ParseWebhook(
            body, new Dictionary<string, string?> { ["X-Yara-Signature"] = Sign(body) }, TimeProvider.System.GetUtcNow());

        result.Status.ShouldBe(FundingWebhookParseStatus.Ok);
        result.Event!.Kind.ShouldBe(FundingWebhookKind.Deposit);
        result.Event.EventId.ShouldBe("evt-1");
        var deposit = result.Event.Deposit!;
        deposit.ProviderDepositId.ShouldBe("dep-9");
        deposit.AccountReference.ShouldBe("wallet-9");
        deposit.Amount.ShouldBe(50m);
        deposit.State.ShouldBe(FundingDepositReportState.Completed);
        deposit.PayerVerified.ShouldBeTrue();
    }

    [Fact]
    public void Webhook_Transfer_Succeeded_Parses_Payout_Key()
    {
        var (provider, _) = Provider();
        var body = """
            {"id":"evt-2","event":"transfer.succeeded","data":{"transfer_id":"t-1","reference":"0123456789abcdef0123456789abcdef","status":"SUCCEEDED"},"created_at":"2026-06-16T03:00:00Z"}
            """;

        var result = provider.ParseWebhook(
            body, new Dictionary<string, string?> { ["X-Yara-Signature"] = Sign(body) }, TimeProvider.System.GetUtcNow());

        result.Status.ShouldBe(FundingWebhookParseStatus.Ok);
        result.Event!.Kind.ShouldBe(FundingWebhookKind.Payout);
        result.Event.PayoutKey.ShouldBe("0123456789abcdef0123456789abcdef");
        result.Event.PayoutState.ShouldBe(FundingPayoutReportState.Completed);
        result.Event.PayoutDetailCode.ShouldBe("SUCCEEDED");
    }

    [Fact]
    public void Webhook_Ignores_Unhandled_Events_And_Rejects_Bad_Signature()
    {
        var (provider, _) = Provider();
        var body = """
            {"id":"evt-3","event":"customer.created","data":{"customer_id":"c-1"},"created_at":"2026-06-16T03:00:00Z"}
            """;

        var ignored = provider.ParseWebhook(
            body, new Dictionary<string, string?> { ["X-Yara-Signature"] = Sign(body) }, TimeProvider.System.GetUtcNow());
        ignored.Status.ShouldBe(FundingWebhookParseStatus.Ok);
        ignored.Event!.PayoutKey.ShouldBe("ignored:evt-3");
        ignored.Event.PayoutState.ShouldBeNull();

        var bad = provider.ParseWebhook(
            body, new Dictionary<string, string?> { ["X-Yara-Signature"] = "deadbeef" }, TimeProvider.System.GetUtcNow());
        bad.Status.ShouldBe(FundingWebhookParseStatus.InvalidSignature);

        var missing = provider.ParseWebhook(body, new Dictionary<string, string?>(), TimeProvider.System.GetUtcNow());
        missing.Status.ShouldBe(FundingWebhookParseStatus.InvalidSignature);

        var malformed = provider.ParseWebhook(
            "not-json", new Dictionary<string, string?> { ["X-Yara-Signature"] = Sign("not-json") }, TimeProvider.System.GetUtcNow());
        malformed.Status.ShouldBe(FundingWebhookParseStatus.Malformed);
    }
}
