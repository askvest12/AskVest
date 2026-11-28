using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AskVest.Modules.Funding.Providers;

/// <summary>
/// The Yara NGN adapter over the private /api/v1 surface, the only live
/// Yara rail for local-currency deposits today. Deposits are onramps: the
/// user funds an exact NGN amount into a single-use PalmPay account and
/// Yara settles the converted USD to the merchant balance. Because an
/// onramp is per-intent rather than a standing instruction, this provider
/// implements <see cref="IFundingDepositIntents"/>; the instruction listing
/// reports an intent-required payload and ListDepositsAsync stays empty
/// since the API exposes no deposit feed. Payouts convert NGN to USD at
/// the published rate and pay NGN bank accounts funded from balance.
/// Webhooks are HMAC-SHA512 hex signatures over the raw body in
/// x-yara-signature; this surface has no timestamp, so replay safety
/// comes from event-id deduplication downstream.
/// </summary>
internal sealed class YaraNgnFundingProvider : IFundingProvider, IFundingDepositIntents
{
    private const string SupportedCurrency = "NGN";
    private const string BalanceCurrency = "USD";
    private const string SignatureHeader = "x-yara-signature";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly string _webhookSecret;

    public YaraNgnFundingProvider(
        HttpClient http,
        string key,
        string apiKey,
        Uri baseUrl,
        string webhookSecret)
    {
        Key = key;
        _webhookSecret = webhookSecret;
        _http = http;
        _http.BaseAddress = baseUrl;
        _http.DefaultRequestHeaders.TryAddWithoutValidation("x-yara-api-key", apiKey);
        // Callers bound every call with their own timeout token.
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public string Key { get; }

    public Task<FundingInstruction> GetOrCreateInstructionAsync(
        string userReference,
        string currency,
        CancellationToken cancellationToken = default)
    {
        RequireNgn(currency);
        // There is no standing NGN account at Yara: deposits are created
        // per intent. The reference doubles as the account anchor so
        // deposit reports resolve back to this funding account.
        var json = JsonSerializer.Serialize(new { depositMode = "intent" }, JsonOptions);
        return Task.FromResult(new FundingInstruction(userReference, json));
    }

    public Task<FundingDepositPage> ListDepositsAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new FundingDepositPage([], null));

    public async Task<FundingDepositIntentResult> CreateDepositIntentAsync(
        string accountReference,
        string intentKey,
        string currency,
        decimal amount,
        CancellationToken cancellationToken = default)
    {
        RequireNgn(currency);
        var reference = $"{accountReference}:{intentKey}";

        // The onramp API has no idempotency key; a retry after an
        // ambiguous failure must reuse the existing onramp for the same
        // reference rather than issue a second payable account.
        var existing = await FindOnrampAsync(reference, cancellationToken);
        if (existing is not null)
        {
            return ToIntent(existing.Value, reference);
        }

        var data = await SendAsync(
            HttpMethod.Post,
            "/api/v1/onramps",
            new YaraOnrampRequest(amount, reference),
            null,
            cancellationToken);
        return ToIntent(data, reference);
    }

    public async Task<FundingDepositItem?> GetDepositIntentAsync(
        string reference,
        CancellationToken cancellationToken = default)
    {
        var onramp = await FindOnrampAsync(reference, cancellationToken);
        return onramp is null ? null : MapOnramp(onramp.Value);
    }

    public async Task<FundingBeneficiaryResult> AddBeneficiaryAsync(
        string userReference,
        string currency,
        IReadOnlyDictionary<string, string> details,
        CancellationToken cancellationToken = default)
    {
        RequireNgn(currency);
        var accountName = RequiredDetail(details, "accountName");
        var accountNumber = RequiredDetail(details, "accountNumber");
        var bankName = RequiredDetail(details, "bankName");
        var bankCode = RequiredDetail(details, "bankCode");
        var country = RequiredDetail(details, "country");

        var data = await SendAsync(
            HttpMethod.Post,
            "/api/v1/recipients",
            new
            {
                recipient_type = "BANK_ACCOUNT",
                name = accountName,
                beneficiary = true,
                bank_details = new
                {
                    bank_code = bankCode,
                    account_number = accountNumber,
                    account_name = accountName,
                    bank_name = bankName,
                    country,
                },
            },
            null,
            cancellationToken);
        var recipientId = StringProperty(data, "id");
        if (string.IsNullOrWhiteSpace(recipientId))
        {
            throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");
        }

        var masked = $"{bankName} ****{accountNumber[^Math.Min(4, accountNumber.Length)..]}";
        return new FundingBeneficiaryResult(recipientId, masked, true);
    }

    public async Task RequestPayoutAsync(
        string withdrawalKey,
        string beneficiaryReference,
        string currency,
        decimal amount,
        CancellationToken cancellationToken = default)
    {
        RequireNgn(currency);
        // The reference is the recipient id our own AddBeneficiaryAsync
        // stored; its format belongs to the provider, not to us.
        if (string.IsNullOrWhiteSpace(beneficiaryReference))
        {
            throw new FundingProviderException(FundingProviderFailureKind.Rejected, "recipient_invalid");
        }

        // The payout endpoint takes a USD source amount; the NGN receive
        // amount converts at the published rate. The sell rate is the
        // conservative NGN-per-USD figure for treasury coverage.
        var existing = await FindPayoutAsync(withdrawalKey, cancellationToken);
        if (existing is not null)
        {
            return;
        }

        var rate = await GetNgnRateAsync(cancellationToken);
        var usdAmount = Math.Ceiling(amount / rate * 100m) / 100m;
        await SendAsync(
            HttpMethod.Post,
            "/api/v1/payout?pair=usd_ngn",
            new
            {
                reference = withdrawalKey,
                amount = usdAmount,
                fromCurrency = BalanceCurrency,
                payoutcurrency = SupportedCurrency,
                recipient_id = beneficiaryReference,
            },
            null,
            cancellationToken);
    }

    public async Task<FundingPayoutStatus> GetPayoutStatusAsync(
        string withdrawalKey,
        CancellationToken cancellationToken = default)
    {
        var payout = await FindPayoutAsync(withdrawalKey, cancellationToken);
        if (payout is null)
        {
            return new FundingPayoutStatus(FundingPayoutReportState.NotFound, null);
        }

        var status = StringProperty(payout.Value, "status");
        return new FundingPayoutStatus(MapPayoutState(status), status);
    }

    public async Task<decimal> GetSettlementBalanceAsync(
        string currency,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(currency, BalanceCurrency, StringComparison.Ordinal)
            && !string.Equals(currency, SupportedCurrency, StringComparison.Ordinal))
        {
            throw new FundingProviderException(FundingProviderFailureKind.NotFound, "currency_unsupported");
        }

        var balance = await GetUsdBalanceAsync(cancellationToken);
        if (string.Equals(currency, BalanceCurrency, StringComparison.Ordinal))
        {
            return balance;
        }

        // The merchant balance is USD; the NGN reserve check compares
        // against NGN liabilities, so report the conservative
        // NGN-equivalent coverage.
        var rate = await GetNgnRateAsync(cancellationToken);
        return balance * rate;
    }

    public FundingWebhookParseResult ParseWebhook(
        string rawBody,
        IReadOnlyDictionary<string, string?> headers,
        DateTimeOffset now)
    {
        if (!headers.TryGetValue(SignatureHeader, out var signature)
            || string.IsNullOrWhiteSpace(signature))
        {
            return new FundingWebhookParseResult(FundingWebhookParseStatus.InvalidSignature, null);
        }

        var expected = Convert.ToHexString(
            HMACSHA512.HashData(Encoding.UTF8.GetBytes(_webhookSecret), Encoding.UTF8.GetBytes(rawBody)))
            .ToLowerInvariant();
        if (!FixedTimeEquals(signature.Trim().ToLowerInvariant(), expected))
        {
            return new FundingWebhookParseResult(FundingWebhookParseStatus.InvalidSignature, null);
        }

        return ParseBody(rawBody);
    }

    private async Task<JsonElement?> FindOnrampAsync(string reference, CancellationToken cancellationToken)
    {
        try
        {
            var data = await SendAsync(
                HttpMethod.Get,
                $"/api/v1/onramps?reference={Uri.EscapeDataString(reference)}",
                null,
                null,
                cancellationToken);
            return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("id", out _)
                ? data
                : null;
        }
        catch (FundingProviderException exception) when (exception.Kind == FundingProviderFailureKind.NotFound)
        {
            return null;
        }
    }

    private async Task<JsonElement?> FindPayoutAsync(string reference, CancellationToken cancellationToken)
    {
        try
        {
            var data = await SendAsync(
                HttpMethod.Get,
                $"/api/v1/payout?reference={Uri.EscapeDataString(reference)}",
                null,
                null,
                cancellationToken);
            return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("id", out _)
                ? data
                : null;
        }
        catch (FundingProviderException exception) when (exception.Kind == FundingProviderFailureKind.NotFound)
        {
            return null;
        }
    }

    private async Task<decimal> GetUsdBalanceAsync(CancellationToken cancellationToken)
    {
        var data = await SendAsync(HttpMethod.Get, "/api/v1/account/balance", null, null, cancellationToken);
        return NumberProperty(data, "balance")
            ?? throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");
    }

    private async Task<decimal> GetNgnRateAsync(CancellationToken cancellationToken)
    {
        var data = await SendAsync(HttpMethod.Get, "/api/rates", null, null, cancellationToken);
        if (data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("sell", out var sell)
            && sell.ValueKind == JsonValueKind.Object
            && sell.TryGetProperty(SupportedCurrency, out var rateElement)
            && rateElement.TryGetDecimal(out var rate)
            && rate > 0m)
        {
            return rate;
        }

        throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");
    }

    private async Task<JsonElement> SendAsync(
        HttpMethod method,
        string path,
        object? payload,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (payload is not null)
        {
            request.Content = JsonContent.Create(payload, options: JsonOptions);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Idempotency-Key", idempotencyKey);
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new FundingProviderException(FundingProviderFailureKind.Transient, "transport_error");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            JsonDocument? document = null;
            try
            {
                document = JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
            }

            using (document)
            {
                if (!response.IsSuccessStatusCode)
                {
                    throw MapFailure(response.StatusCode, document);
                }

                if (document is null
                    || !document.RootElement.TryGetProperty("data", out var data))
                {
                    throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");
                }

                return data.Clone();
            }
        }
    }

    private static FundingProviderException MapFailure(HttpStatusCode status, JsonDocument? document)
    {
        var code = ExtractErrorCode(document);
        return status switch
        {
            HttpStatusCode.BadRequest => new FundingProviderException(
                FundingProviderFailureKind.Rejected, code ?? "bad_request"),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new FundingProviderException(
                FundingProviderFailureKind.Authentication),
            HttpStatusCode.NotFound => new FundingProviderException(
                FundingProviderFailureKind.NotFound, code ?? "not_found"),
            HttpStatusCode.TooManyRequests => new FundingProviderException(
                FundingProviderFailureKind.RateLimited, code ?? "rate_limited"),
            _ => new FundingProviderException(FundingProviderFailureKind.Transient, code ?? "provider_error"),
        };
    }

    private static string? ExtractErrorCode(JsonDocument? document)
    {
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return document.RootElement.TryGetProperty("error", out var error)
            && error.ValueKind == JsonValueKind.String
            ? error.GetString()
            : null;
    }

    private static FundingDepositIntentResult ToIntent(JsonElement onramp, string reference)
    {
        var data = onramp.Clone();
        var id = StringProperty(data, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");
        }

        var json = JsonSerializer.Serialize(new
        {
            onrampId = id,
            status = StringProperty(data, "status"),
            fundingStatus = StringProperty(data, "funding_status"),
            expectedNgnAmount = NumberProperty(data, "expected_ngn_amount"),
            quotedUsdAmount = NumberProperty(data, "quoted_usd_amount"),
            fundingAccount = data.TryGetProperty("funding_account", out var account)
                && account.ValueKind == JsonValueKind.Object
                ? new
                {
                    accountNumber = StringProperty(account, "account_number"),
                    bankName = StringProperty(account, "bank_name"),
                    bankCode = StringProperty(account, "bank_code"),
                    beneficiaryName = StringProperty(account, "beneficiary_name"),
                    narration = StringProperty(account, "narration"),
                    expectedAmount = NumberProperty(account, "expected_amount"),
                    currency = StringProperty(account, "currency"),
                    expiresAt = StringProperty(account, "expires_at"),
                }
                : null,
        }, JsonOptions);
        return new FundingDepositIntentResult(reference, id, json);
    }

    private static FundingDepositItem? MapOnramp(JsonElement onramp)
    {
        var id = StringProperty(onramp, "id");
        var reference = StringProperty(onramp, "reference");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        var accountReference = AccountReferenceOf(reference);
        var received = NumberProperty(onramp, "received_amount");
        var net = NumberProperty(onramp, "net_source_amount");
        var expected = NumberProperty(onramp, "expected_ngn_amount");
        var amount = FirstPositive(net, received, expected);
        if (amount is null)
        {
            return null;
        }

        var fee = received is not null && net is not null
            ? Math.Max(0m, received.Value - net.Value)
            : 0m;
        var observed = ParseTime(StringProperty(onramp, "updated_at"))
            ?? ParseTime(StringProperty(onramp, "created_at"))
            ?? DateTimeOffset.MinValue;
        return new FundingDepositItem(
            id,
            accountReference,
            SupportedCurrency,
            amount.Value,
            fee,
            false,
            MapOnrampState(onramp),
            observed);
    }

    private static FundingDepositReportState MapOnrampState(JsonElement onramp)
    {
        var status = (StringProperty(onramp, "status") ?? string.Empty).ToUpperInvariant();
        var funding = (StringProperty(onramp, "funding_status") ?? string.Empty).ToUpperInvariant();
        if (status.Contains("PAYOUT_SUCCESS", StringComparison.Ordinal)
            || status.Contains("COMPLETED", StringComparison.Ordinal))
        {
            return FundingDepositReportState.Completed;
        }

        if (status.Contains("PAYOUT_FAILED", StringComparison.Ordinal)
            || funding is "FAILED" or "EXPIRED")
        {
            return FundingDepositReportState.Failed;
        }

        // REVIEW_REQUIRED and in-flight states stay pending: funds are
        // never released on uncertainty.
        return FundingDepositReportState.Pending;
    }

    private static FundingPayoutReportState MapPayoutState(string? status)
    {
        var normalized = (status ?? string.Empty).ToUpperInvariant();
        if (normalized.Contains("SUCCESS", StringComparison.Ordinal)
            || normalized.Contains("COMPLETED", StringComparison.Ordinal))
        {
            return FundingPayoutReportState.Completed;
        }

        if (normalized.Contains("FAIL", StringComparison.Ordinal))
        {
            return FundingPayoutReportState.Failed;
        }

        return FundingPayoutReportState.Pending;
    }

    private static FundingWebhookParseResult ParseBody(string rawBody)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(rawBody);
        }
        catch (JsonException)
        {
            return new FundingWebhookParseResult(FundingWebhookParseStatus.Malformed, null);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("event", out var eventElement)
                || eventElement.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(eventElement.GetString()))
            {
                return new FundingWebhookParseResult(FundingWebhookParseStatus.Malformed, null);
            }

            var eventName = eventElement.GetString()!;
            var data = root.TryGetProperty("data", out var dataElement)
                && dataElement.ValueKind == JsonValueKind.Object
                ? dataElement
                : default;
            var eventId = data.ValueKind == JsonValueKind.Object
                ? StringProperty(data, "eventId")
                    ?? $"{StringProperty(data, "onrampId") ?? StringProperty(data, "payoutId") ?? "unknown"}:{eventName}"
                : $"unknown:{eventName}";
            var observedAt = root.TryGetProperty("createdAt", out var createdAt)
                ? ParseTime(createdAt) ?? DateTimeOffset.MinValue
                : DateTimeOffset.MinValue;

            switch (eventName)
            {
                case "ONRAMP_CREATED":
                case "ONRAMP_FUNDING_RECEIVED":
                case "ONRAMP_COMPLETED":
                case "ONRAMP_FAILED":
                    var deposit = MapWebhookOnramp(data, observedAt, eventName);
                    return deposit is null
                        ? new FundingWebhookParseResult(FundingWebhookParseStatus.Malformed, null)
                        : new FundingWebhookParseResult(
                            FundingWebhookParseStatus.Ok,
                            new FundingWebhookEventData(
                                eventId, FundingWebhookKind.Deposit, deposit, null, null, null));
                case "PAYOUT_INITIATED":
                case "PAYOUT_SUCCESS":
                case "PAYOUT_FAILED":
                    var payout = MapWebhookPayout(data, eventName);
                    return payout is null
                        ? new FundingWebhookParseResult(FundingWebhookParseStatus.Malformed, null)
                        : new FundingWebhookParseResult(
                            FundingWebhookParseStatus.Ok,
                            new FundingWebhookEventData(
                                eventId, FundingWebhookKind.Payout, null, payout.Value.Key,
                                payout.Value.State, payout.Value.Detail));
                default:
                    // Events this adapter does not act on are acknowledged so
                    // Yara stops retrying; the dedupe row records the outcome.
                    return new FundingWebhookParseResult(
                        FundingWebhookParseStatus.Ok,
                        new FundingWebhookEventData(
                            eventId, FundingWebhookKind.Payout, null, $"ignored:{eventId}", null, null));
            }
        }
    }

    private static FundingDepositItem? MapWebhookOnramp(
        JsonElement data,
        DateTimeOffset observedAt,
        string eventName)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var onrampId = StringProperty(data, "onrampId");
        var reference = StringProperty(data, "reference");
        if (string.IsNullOrWhiteSpace(onrampId) || string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        var received = NumberProperty(data, "receivedAmount");
        var net = NumberProperty(data, "netSourceAmount");
        var expected = NumberProperty(data, "sourceAmount");
        var amount = FirstPositive(net, received, expected);
        if (amount is null)
        {
            return null;
        }

        var fee = received is not null && net is not null
            ? Math.Max(0m, received.Value - net.Value)
            : 0m;
        var state = eventName switch
        {
            "ONRAMP_COMPLETED" => FundingDepositReportState.Completed,
            "ONRAMP_FAILED" => FundingDepositReportState.Failed,
            _ => FundingDepositReportState.Pending,
        };
        return new FundingDepositItem(
            onrampId,
            AccountReferenceOf(reference),
            SupportedCurrency,
            amount.Value,
            fee,
            false,
            state,
            observedAt);
    }

    private static (string Key, FundingPayoutReportState State, string? Detail)? MapWebhookPayout(
        JsonElement data,
        string eventName)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var reference = StringProperty(data, "reference");
        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        var state = eventName switch
        {
            "PAYOUT_SUCCESS" => FundingPayoutReportState.Completed,
            "PAYOUT_FAILED" => FundingPayoutReportState.Failed,
            _ => FundingPayoutReportState.Pending,
        };
        return (reference, state, eventName);
    }

    private static string AccountReferenceOf(string reference)
    {
        var separator = reference.IndexOf(':', StringComparison.Ordinal);
        return separator > 0 ? reference[..separator] : reference;
    }

    private static string RequiredDetail(IReadOnlyDictionary<string, string> details, string key)
    {
        if (!details.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
        {
            throw new FundingProviderException(FundingProviderFailureKind.Rejected, $"{key}_required");
        }

        return value.Trim();
    }

    private static string? StringProperty(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static decimal? FirstPositive(params decimal?[] values)
        => values.FirstOrDefault(value => value is > 0m);

    private static decimal? NumberProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(name, out var property))
        {
            return null;
        }

        return property.ValueKind switch
        {
            JsonValueKind.Number when property.TryGetDecimal(out var number) => number,
            JsonValueKind.String when decimal.TryParse(
                property.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    private static DateTimeOffset? ParseTime(JsonElement element)
        => element.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(element.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;

    private static DateTimeOffset? ParseTime(string? value)
        => value is not null
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;

    private static bool FixedTimeEquals(string provided, string expected)
    {
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        return providedBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }

    private static void RequireNgn(string currency)
    {
        if (!string.Equals(currency, SupportedCurrency, StringComparison.Ordinal))
        {
            throw new FundingProviderException(FundingProviderFailureKind.NotFound, "currency_unsupported");
        }
    }
}
