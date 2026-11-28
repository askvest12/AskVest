using System.Net;
using System.Text;
using System.Text.Json;
using AskVest.Modules.Funding.Providers;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests.Funding;

public sealed class YaraNgnFundingProviderTests
{
    private const string Secret = "yara-ngn-webhook-secret-with-32-plus-bytes";
    private const string ApiKey = "yara-api-key-0123456789abcdef";
    private const string OnrampId = "460b5fc1-3b52-4aa2-a1b5-eb359bf20f7d";
    private const string RecipientId = "8d3dc7d0-8db7-4e84-93e0-0c4d04802da4";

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

    private static (YaraNgnFundingProvider Provider, StubHandler Handler) Provider()
    {
        var handler = new StubHandler();
        var http = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://api.yara.test"),
        };
        return (new YaraNgnFundingProvider(http, "yara-ngn", ApiKey, new Uri("https://api.yara.test"), Secret), handler);
    }

    private static string Envelope(string dataJson)
        => $"{{\"data\":{dataJson},\"message\":\"success\"}}";

    private static string OnrampJson(
        string status = "DEPOSIT_PENDING",
        string fundingStatus = "ACTIVE",
        string reference = "acct-1:intent-1",
        string received = "0",
        string net = "0")
        => $"{{\"id\":\"{OnrampId}\",\"reference\":\"{reference}\",\"status\":\"{status}\","
            + $"\"funding_status\":\"{fundingStatus}\",\"expected_ngn_amount\":3000,"
            + $"\"quoted_usd_amount\":2.11,\"received_amount\":{received},\"net_source_amount\":{net},"
            + "\"funding_account\":{\"provider\":\"palmpay\",\"account_number\":\"8776644943\","
            + "\"bank_name\":\"PalmPay\",\"bank_code\":\"100033\",\"beneficiary_name\":\"AskVest\","
            + "\"narration\":\"Yara/AskVest\",\"expected_amount\":3000,\"currency\":\"NGN\","
            + "\"expires_at\":\"2026-07-09T03:59:59Z\"},"
            + "\"created_at\":\"2026-07-09T03:29:59Z\",\"updated_at\":\"2026-07-09T03:33:30Z\"}";

    private static string PayoutJson(string status = "initiated")
        => $"{{\"id\":\"p1\",\"reference\":\"key-1\",\"status\":\"{status}\",\"amount\":20,"
            + "\"amountUSD\":20,\"fiatPayoutAmount\":29020,\"payoutCurrency\":\"NGN\"}";

    private static string RatesJson()
        => "{\"baseCurrency\":\"USD\",\"buy\":{\"NGN\":1615.0},\"sell\":{\"NGN\":1448.5},\"expiresAt\":1762351070}";

    private static string Sign(string body)
        => Convert.ToHexString(
            System.Security.Cryptography.HMACSHA512.HashData(
                Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(body)))
            .ToLowerInvariant();

    [Fact]
    public async Task Instruction_Is_Intent_Mode_And_Ngn_Only()
    {
        var (provider, handler) = Provider();

        var result = await provider.GetOrCreateInstructionAsync(
            "user-1", "NGN", TestContext.Current.CancellationToken);

        result.ProviderReference.ShouldBe("user-1");
        result.InstructionJson.ShouldContain("\"depositMode\":\"intent\"");
        handler.Requests.ShouldBeEmpty();

        var error = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.GetOrCreateInstructionAsync("user-1", "USD", TestContext.Current.CancellationToken));
        error.ReasonCode.ShouldBe("currency_unsupported");
    }

    [Fact]
    public async Task Deposit_List_Is_Empty_Because_No_Feed_Exists()
    {
        var (provider, handler) = Provider();
        var page = await provider.ListDepositsAsync(null, 50, TestContext.Current.CancellationToken);
        page.Items.ShouldBeEmpty();
        page.NextCursor.ShouldBeNull();
        handler.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Intent_Creates_Onramp_With_Composite_Reference()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.NotFound, "{\"error\":\"not found\"}");
        handler.Enqueue(HttpStatusCode.OK, Envelope(OnrampJson()));

        var intent = await provider.CreateDepositIntentAsync(
            "acct-1", "intent-1", "NGN", 3000m, TestContext.Current.CancellationToken);

        intent.Reference.ShouldBe("acct-1:intent-1");
        intent.ProviderDepositId.ShouldBe(OnrampId);
        intent.InstructionJson.ShouldContain("8776644943");
        intent.InstructionJson.ShouldContain("PalmPay");

        handler.Requests.Count.ShouldBe(2);
        handler.Requests[0].RequestUri!.ToString()
            .ShouldBe("https://api.yara.test/api/v1/onramps?reference=acct-1%3Aintent-1");
        handler.Requests[1].Method.ShouldBe(HttpMethod.Post);
        handler.Requests[1].RequestUri!.ToString().ShouldBe("https://api.yara.test/api/v1/onramps");
        handler.Bodies[1].ShouldContain("\"amount\":3000");
        handler.Bodies[1].ShouldContain("\"reference\":\"acct-1:intent-1\"");
        handler.Requests[1].Headers.GetValues("x-yara-api-key").ShouldHaveSingleItem().ShouldBe(ApiKey);
    }

    [Fact]
    public async Task Intent_Reuses_Existing_Onramp_For_Same_Reference()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, Envelope(OnrampJson()));

        var intent = await provider.CreateDepositIntentAsync(
            "acct-1", "intent-1", "NGN", 3000m, TestContext.Current.CancellationToken);

        intent.ProviderDepositId.ShouldBe(OnrampId);
        handler.Requests.ShouldHaveSingleItem();
        handler.Requests[0].Method.ShouldBe(HttpMethod.Get);
    }

    [Fact]
    public async Task Intent_Status_Maps_Onramp_Lifecycle()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, Envelope(
            OnrampJson("PAYOUT_SUCCESS", "PAID", received: "3000", net: "2950")));

        var item = await provider.GetDepositIntentAsync(
            "acct-1:intent-1", TestContext.Current.CancellationToken);

        item.ShouldNotBeNull();
        item.ProviderDepositId.ShouldBe(OnrampId);
        item.AccountReference.ShouldBe("acct-1");
        item.Currency.ShouldBe("NGN");
        item.Amount.ShouldBe(2950m);
        item.ProviderFee.ShouldBe(50m);
        item.PayerVerified.ShouldBeFalse();
        item.State.ShouldBe(FundingDepositReportState.Completed);
        item.ObservedAt.ShouldBe(new DateTimeOffset(2026, 7, 9, 3, 33, 30, TimeSpan.Zero));
    }

    [Fact]
    public async Task Intent_Status_Review_Required_Stays_Pending()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, Envelope(
            OnrampJson("REVIEW_REQUIRED", "REVIEW_REQUIRED", received: "3000", net: "2950")));

        var item = await provider.GetDepositIntentAsync(
            "acct-1:intent-1", TestContext.Current.CancellationToken);

        item!.State.ShouldBe(FundingDepositReportState.Pending);
    }

    [Fact]
    public async Task Intent_Status_Expired_Funding_Fails()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, Envelope(OnrampJson("DEPOSIT_PENDING", "EXPIRED")));

        var item = await provider.GetDepositIntentAsync(
            "acct-1:intent-1", TestContext.Current.CancellationToken);

        item!.State.ShouldBe(FundingDepositReportState.Failed);
    }

    [Fact]
    public async Task Intent_Status_Unknown_Reference_Returns_Null()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.NotFound, "{\"error\":\"not found\"}");

        var item = await provider.GetDepositIntentAsync(
            "acct-1:missing", TestContext.Current.CancellationToken);

        item.ShouldBeNull();
    }

    [Fact]
    public async Task Beneficiary_Creates_Ngn_Recipient()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, Envelope(
            $"{{\"id\":\"{RecipientId}\",\"recipient_type\":\"BANK_ACCOUNT\",\"name\":\"Ada\",\"beneficiary\":true}}"));

        var result = await provider.AddBeneficiaryAsync(
            "user-1", "NGN",
            new Dictionary<string, string>
            {
                ["accountName"] = "Ada Okafor",
                ["accountNumber"] = "0123456789",
                ["bankName"] = "GTBank",
                ["bankCode"] = "058",
                ["country"] = "NG",
            },
            TestContext.Current.CancellationToken);

        result.ProviderReference.ShouldBe(RecipientId);
        result.MaskedDisplay.ShouldBe("GTBank ****6789");
        result.NameMatch.ShouldBeTrue();
        handler.Requests[0].RequestUri!.ToString().ShouldBe("https://api.yara.test/api/v1/recipients");
        handler.Bodies[0].ShouldContain("\"recipient_type\":\"BANK_ACCOUNT\"");
        handler.Bodies[0].ShouldContain("\"bank_code\":\"058\"");
        handler.Bodies[0].ShouldContain("\"account_number\":\"0123456789\"");
    }

    [Fact]
    public async Task Beneficiary_Requires_All_Ngn_Fields()
    {
        var (provider, _) = Provider();

        var error = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.AddBeneficiaryAsync(
                "user-1", "NGN",
                new Dictionary<string, string> { ["accountName"] = "Ada" },
                TestContext.Current.CancellationToken));
        error.Kind.ShouldBe(FundingProviderFailureKind.Rejected);
        error.ReasonCode.ShouldBe("accountNumber_required");
    }

    [Fact]
    public async Task Payout_Converts_Ngn_To_Usd_And_Submits()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.NotFound, "{\"error\":\"not found\"}");
        handler.Enqueue(HttpStatusCode.OK, Envelope(RatesJson()));
        handler.Enqueue(HttpStatusCode.OK, Envelope(PayoutJson()));

        await provider.RequestPayoutAsync(
            "key-1", RecipientId, "NGN", 28971m, TestContext.Current.CancellationToken);

        handler.Requests.Count.ShouldBe(3);
        handler.Requests[0].RequestUri!.ToString()
            .ShouldBe("https://api.yara.test/api/v1/payout?reference=key-1");
        handler.Requests[1].RequestUri!.ToString().ShouldBe("https://api.yara.test/api/rates");
        handler.Requests[2].RequestUri!.ToString()
            .ShouldBe("https://api.yara.test/api/v1/payout?pair=usd_ngn");
        // 28971 NGN / 1448.5 NGN-per-USD = 20.00069 -> ceil to 20.01 USD
        handler.Bodies[2].ShouldContain("\"amount\":20.01");
        handler.Bodies[2].ShouldContain("\"reference\":\"key-1\"");
        handler.Bodies[2].ShouldContain("\"fromCurrency\":\"USD\"");
        handler.Bodies[2].ShouldContain("\"payoutcurrency\":\"NGN\"");
        handler.Bodies[2].ShouldContain($"\"recipient_id\":\"{RecipientId}\"");
    }

    [Fact]
    public async Task Payout_Is_Idempotent_And_Validates_Inputs()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, Envelope(PayoutJson()));
        await provider.RequestPayoutAsync(
            "key-1", RecipientId, "NGN", 100m, TestContext.Current.CancellationToken);
        handler.Requests.ShouldHaveSingleItem();

        var badRecipient = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.RequestPayoutAsync("k", "  ", "NGN", 10m, TestContext.Current.CancellationToken));
        badRecipient.ReasonCode.ShouldBe("recipient_invalid");

        var badCurrency = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.RequestPayoutAsync("k", RecipientId, "USD", 10m, TestContext.Current.CancellationToken));
        badCurrency.ReasonCode.ShouldBe("currency_unsupported");
    }

    [Fact]
    public async Task Payout_Status_Maps_Provider_States()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, Envelope(PayoutJson("PAYOUT_SUCCESS")));
        var done = await provider.GetPayoutStatusAsync("key-1", TestContext.Current.CancellationToken);
        done.State.ShouldBe(FundingPayoutReportState.Completed);
        done.DetailCode.ShouldBe("PAYOUT_SUCCESS");

        var (provider2, handler2) = Provider();
        handler2.Enqueue(HttpStatusCode.OK, Envelope(PayoutJson("initiated")));
        var pending = await provider2.GetPayoutStatusAsync("key-1", TestContext.Current.CancellationToken);
        pending.State.ShouldBe(FundingPayoutReportState.Pending);

        var (provider3, handler3) = Provider();
        handler3.Enqueue(HttpStatusCode.NotFound, "{\"error\":\"not found\"}");
        var missing = await provider3.GetPayoutStatusAsync("key-1", TestContext.Current.CancellationToken);
        missing.State.ShouldBe(FundingPayoutReportState.NotFound);
    }

    [Fact]
    public async Task Settlement_Balance_Reads_Usd_And_Ngn_Equivalent()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.OK, Envelope("{\"balance\":1250.5}"));
        handler.Enqueue(HttpStatusCode.OK, Envelope("{\"balance\":1250.5}"));
        handler.Enqueue(HttpStatusCode.OK, Envelope(RatesJson()));

        var usd = await provider.GetSettlementBalanceAsync("USD", TestContext.Current.CancellationToken);
        usd.ShouldBe(1250.5m);

        var ngn = await provider.GetSettlementBalanceAsync("NGN", TestContext.Current.CancellationToken);
        ngn.ShouldBe(1250.5m * 1448.5m);

        var error = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.GetSettlementBalanceAsync("GHS", TestContext.Current.CancellationToken));
        error.ReasonCode.ShouldBe("currency_unsupported");
    }

    [Fact]
    public async Task Http_Errors_Map_To_Provider_Kinds()
    {
        var (provider, handler) = Provider();
        handler.Enqueue(HttpStatusCode.TooManyRequests, "{\"error\":\"slow down\"}");
        var rateLimited = await Should.ThrowAsync<FundingProviderException>(() =>
            provider.GetSettlementBalanceAsync("USD", TestContext.Current.CancellationToken));
        rateLimited.Kind.ShouldBe(FundingProviderFailureKind.RateLimited);

        var (provider2, handler2) = Provider();
        handler2.Enqueue(HttpStatusCode.Unauthorized, "{}");
        var auth = await Should.ThrowAsync<FundingProviderException>(() =>
            provider2.GetSettlementBalanceAsync("USD", TestContext.Current.CancellationToken));
        auth.Kind.ShouldBe(FundingProviderFailureKind.Authentication);

        var (provider3, handler3) = Provider();
        handler3.Enqueue(HttpStatusCode.BadRequest, "{\"error\":\"invalid amount\"}");
        var rejected = await Should.ThrowAsync<FundingProviderException>(() =>
            provider3.GetSettlementBalanceAsync("USD", TestContext.Current.CancellationToken));
        rejected.Kind.ShouldBe(FundingProviderFailureKind.Rejected);
        rejected.ReasonCode.ShouldBe("invalid amount");
    }

    [Fact]
    public void Webhook_Onramp_Completed_Parses_Deposit()
    {
        var (provider, _) = Provider();
        var body = """
            {"createdAt":"2026-07-09T03:33:30Z","event":"ONRAMP_COMPLETED","data":{"eventId":"460b5fc1-3b52-4aa2-a1b5-eb359bf20f7d:ONRAMP_COMPLETED","onrampId":"460b5fc1-3b52-4aa2-a1b5-eb359bf20f7d","reference":"acct-1:intent-1","status":"completed","fundingStatus":"PAID","sourceAmount":3000,"sourceCurrency":"NGN","receivedAmount":3000,"receivedAmountUsd":2.11,"netSourceAmount":2950,"payoutAmount":2.11,"payoutCurrency":"USD","recipientType":"YARA_TAG","fundingAccountNumber":"8776644943","failureReason":""}}
            """;

        var result = provider.ParseWebhook(
            body, new Dictionary<string, string?> { ["x-yara-signature"] = Sign(body) }, TimeProvider.System.GetUtcNow());

        result.Status.ShouldBe(FundingWebhookParseStatus.Ok);
        result.Event!.Kind.ShouldBe(FundingWebhookKind.Deposit);
        result.Event.EventId.ShouldBe("460b5fc1-3b52-4aa2-a1b5-eb359bf20f7d:ONRAMP_COMPLETED");
        var deposit = result.Event.Deposit!;
        deposit.ProviderDepositId.ShouldBe(OnrampId);
        deposit.AccountReference.ShouldBe("acct-1");
        deposit.Currency.ShouldBe("NGN");
        deposit.Amount.ShouldBe(2950m);
        deposit.ProviderFee.ShouldBe(50m);
        deposit.PayerVerified.ShouldBeFalse();
        deposit.State.ShouldBe(FundingDepositReportState.Completed);
    }

    [Fact]
    public void Webhook_Onramp_Funding_Received_Stays_Pending()
    {
        var (provider, _) = Provider();
        var body = """
            {"createdAt":"2026-07-09T03:33:29Z","event":"ONRAMP_FUNDING_RECEIVED","data":{"eventId":"x:ONRAMP_FUNDING_RECEIVED","onrampId":"x","reference":"acct:int","status":"funding_received","fundingStatus":"PAID","sourceAmount":3000,"receivedAmount":3000,"netSourceAmount":2950}}
            """;

        var result = provider.ParseWebhook(
            body, new Dictionary<string, string?> { ["x-yara-signature"] = Sign(body) }, TimeProvider.System.GetUtcNow());

        result.Event!.Deposit!.State.ShouldBe(FundingDepositReportState.Pending);
    }

    [Fact]
    public void Webhook_Payout_Success_Parses_Key()
    {
        var (provider, _) = Provider();
        var body = """
            {"createdAt":"2026-07-09T04:00:00Z","event":"PAYOUT_SUCCESS","data":{"eventId":"evt_p1","payoutId":"p1","reference":"0123456789abcdef0123456789abcdef","status":"completed","amount":20,"fiatAmount":29020,"payoutCurrency":"NGN"}}
            """;

        var result = provider.ParseWebhook(
            body, new Dictionary<string, string?> { ["x-yara-signature"] = Sign(body) }, TimeProvider.System.GetUtcNow());

        result.Event!.Kind.ShouldBe(FundingWebhookKind.Payout);
        result.Event.PayoutKey.ShouldBe("0123456789abcdef0123456789abcdef");
        result.Event.PayoutState.ShouldBe(FundingPayoutReportState.Completed);
        result.Event.PayoutDetailCode.ShouldBe("PAYOUT_SUCCESS");
    }

    [Fact]
    public void Webhook_Rejects_Bad_Signature_And_Ignores_Other_Events()
    {
        var (provider, _) = Provider();
        var body = """
            {"createdAt":"2026-07-09T04:00:00Z","event":"TRANSFER_SUCCESS","data":{"eventId":"evt_t1","reference":"r1"}}
            """;

        var ignored = provider.ParseWebhook(
            body, new Dictionary<string, string?> { ["x-yara-signature"] = Sign(body) }, TimeProvider.System.GetUtcNow());
        ignored.Status.ShouldBe(FundingWebhookParseStatus.Ok);
        ignored.Event!.PayoutKey.ShouldBe("ignored:evt_t1");
        ignored.Event.PayoutState.ShouldBeNull();

        var bad = provider.ParseWebhook(
            body, new Dictionary<string, string?> { ["x-yara-signature"] = "deadbeef" }, TimeProvider.System.GetUtcNow());
        bad.Status.ShouldBe(FundingWebhookParseStatus.InvalidSignature);

        var missing = provider.ParseWebhook(body, new Dictionary<string, string?>(), TimeProvider.System.GetUtcNow());
        missing.Status.ShouldBe(FundingWebhookParseStatus.InvalidSignature);

        var malformed = provider.ParseWebhook(
            "not-json", new Dictionary<string, string?> { ["x-yara-signature"] = Sign("not-json") }, TimeProvider.System.GetUtcNow());
        malformed.Status.ShouldBe(FundingWebhookParseStatus.Malformed);
    }
}
