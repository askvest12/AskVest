using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AskVest.Modules.Funding.Providers;

/// <summary>
/// The Yara funding adapter. Every Yara rail settles to a single merchant
/// USD balance, so this provider serves the USD funding currency only:
/// deposits are confirmed stablecoin wallet transfers reported as USD,
/// payouts are balance-funded transfers to dashboard-whitelisted
/// recipients, and the settlement balance is the merchant USD balance.
/// Yara exposes no recipient management API, so beneficiary references
/// are recipient ids whitelisted in the Yara dashboard; the payout quote
/// is the point of verification and the beneficiary cooling-off window
/// is the review period. Webhooks are HMAC-SHA256 hex signatures over the
/// raw body in X-Yara-Signature with no timestamp; replay safety comes
/// from event-id deduplication downstream.
/// </summary>
internal sealed class YaraFundingProvider : IFundingProvider
{
    private const string SupportedCurrency = "USD";
    private const string SignatureHeader = "X-Yara-Signature";
    private const int MaxListPages = 25;
    private const int PageSize = 200;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly string _webhookSecret;

    public YaraFundingProvider(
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

    public async Task<FundingInstruction> GetOrCreateInstructionAsync(
        string userReference,
        string currency,
        CancellationToken cancellationToken = default)
    {
        RequireUsd(currency);
        var label = $"askvest:{userReference}";
        var wallet = await FindWalletAsync(label, cancellationToken)
            ?? await CreateWalletAsync(label, userReference, cancellationToken);

        var json = JsonSerializer.Serialize(new
        {
            walletId = wallet.Id,
            label = wallet.Label,
            destinations = wallet.Destinations.Select(destination => new
            {
                chain = destination.Chain,
                address = destination.Address,
                status = destination.Status,
            }),
        }, JsonOptions);
        return new FundingInstruction(wallet.Id, json);
    }

    public async Task<FundingDepositPage> ListDepositsAsync(
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var page = int.TryParse(cursor, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed >= 1
            ? parsed
            : 1;
        var take = Math.Clamp(limit, 1, PageSize);
        var data = await SendAsync(
            HttpMethod.Get, $"/v1/deposits?limit={take}&page={page}", null, null, cancellationToken);
        var result = Deserialize<YaraPage<YaraDeposit>>(data);
        if (result is null)
        {
            throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");
        }

        var items = result.Items
            .Select(MapDeposit)
            .OfType<FundingDepositItem>()
            .ToList();
        var next = page < result.TotalPages ? (page + 1).ToString(CultureInfo.InvariantCulture) : null;
        return new FundingDepositPage(items, next);
    }

    public Task<FundingBeneficiaryResult> AddBeneficiaryAsync(
        string userReference,
        string currency,
        IReadOnlyDictionary<string, string> details,
        CancellationToken cancellationToken = default)
    {
        RequireUsd(currency);
        if (!details.TryGetValue("recipientId", out var raw)
            || !Guid.TryParse(raw, out var recipientId))
        {
            throw new FundingProviderException(FundingProviderFailureKind.Rejected, "recipient_id_invalid");
        }

        var masked = details.TryGetValue("maskedAccount", out var display)
            && !string.IsNullOrWhiteSpace(display)
            && display.Length <= 64
            ? display.Trim()
            : $"recipient {recipientId.ToString("N")[..8]}";
        return Task.FromResult(new FundingBeneficiaryResult(
            recipientId.ToString("D"), masked, true));
    }

    public async Task RequestPayoutAsync(
        string withdrawalKey,
        string beneficiaryReference,
        string currency,
        decimal amount,
        CancellationToken cancellationToken = default)
    {
        RequireUsd(currency);
        if (!Guid.TryParse(beneficiaryReference, out _))
        {
            throw new FundingProviderException(FundingProviderFailureKind.Rejected, "recipient_invalid");
        }

        var quote = await SendAsync(
            HttpMethod.Post,
            "/v1/transfers/quotes",
            new YaraQuoteRequest(
                beneficiaryReference,
                new YaraAmountRequest(
                    amount.ToString(CultureInfo.InvariantCulture), SupportedCurrency),
                new YaraFundingSourceRequest("BALANCE")),
            $"{withdrawalKey}:quote",
            cancellationToken);
        var quoteId = Required(quote, "id");
        await SendAsync(
            HttpMethod.Post,
            "/v1/transfers",
            new YaraTransferRequest(quoteId, withdrawalKey),
            withdrawalKey,
            cancellationToken);
    }

    public async Task<FundingPayoutStatus> GetPayoutStatusAsync(
        string withdrawalKey,
        CancellationToken cancellationToken = default)
    {
        for (var page = 1; page <= MaxListPages; page++)
        {
            var data = await SendAsync(
                HttpMethod.Get, $"/v1/transfers?limit={PageSize}&page={page}", null, null, cancellationToken);
            var result = Deserialize<YaraPage<YaraTransfer>>(data);
            if (result is null)
            {
                throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");
            }

            foreach (var transfer in result.Items)
            {
                if (string.Equals(transfer.Reference, withdrawalKey, StringComparison.Ordinal))
                {
                    return new FundingPayoutStatus(MapTransferState(transfer.Status), transfer.Status);
                }
            }

            if (page >= result.TotalPages)
            {
                break;
            }
        }

        return new FundingPayoutStatus(FundingPayoutReportState.NotFound, null);
    }

    public async Task<decimal> GetSettlementBalanceAsync(
        string currency,
        CancellationToken cancellationToken = default)
    {
        RequireUsd(currency);
        var data = await SendAsync(HttpMethod.Get, "/v1/balance", null, null, cancellationToken);
        var balance = Deserialize<YaraBalance>(data)
            ?? throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");
        return ParseDecimal(balance.Available);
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
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(_webhookSecret), Encoding.UTF8.GetBytes(rawBody)))
            .ToLowerInvariant();
        if (!FixedTimeEquals(signature.Trim().ToLowerInvariant(), expected))
        {
            return new FundingWebhookParseResult(FundingWebhookParseStatus.InvalidSignature, null);
        }

        return ParseBody(rawBody);
    }

    private async Task<YaraWallet?> FindWalletAsync(string label, CancellationToken cancellationToken)
    {
        for (var page = 1; page <= MaxListPages; page++)
        {
            var data = await SendAsync(
                HttpMethod.Get, $"/v1/wallets?limit={PageSize}&page={page}", null, null, cancellationToken);
            var result = Deserialize<YaraPage<YaraWallet>>(data);
            if (result is null)
            {
                throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");
            }

            var match = result.Items.FirstOrDefault(
                wallet => string.Equals(wallet.Label, label, StringComparison.Ordinal));
            if (match is not null)
            {
                return match;
            }

            if (page >= result.TotalPages)
            {
                return null;
            }
        }

        // The wallet may exist beyond the scan bound; refuse rather than
        // risk provisioning a duplicate that would split deposits.
        throw new FundingProviderException(FundingProviderFailureKind.Transient, "wallet_scan_incomplete");
    }

    private async Task<YaraWallet> CreateWalletAsync(
        string label,
        string userReference,
        CancellationToken cancellationToken)
    {
        var data = await SendAsync(
            HttpMethod.Post,
            "/v1/wallets",
            new YaraWalletRequest(label),
            $"wallet:{userReference}",
            cancellationToken);
        return Deserialize<YaraWallet>(data)
            ?? throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");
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
            HttpStatusCode.Conflict => new FundingProviderException(
                FundingProviderFailureKind.Rejected, code ?? "conflict"),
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

        if (!document.RootElement.TryGetProperty("error", out var error))
        {
            return null;
        }

        if (error.ValueKind == JsonValueKind.String)
        {
            return error.GetString();
        }

        return error.ValueKind == JsonValueKind.Object
            && error.TryGetProperty("code", out var code)
            && code.ValueKind == JsonValueKind.String
            ? code.GetString()
            : null;
    }

    private static T? Deserialize<T>(JsonElement data)
        where T : class
        => data.Deserialize<T>(JsonOptions);

    private static FundingDepositItem? MapDeposit(YaraDeposit deposit)
    {
        if (string.IsNullOrWhiteSpace(deposit.Id)
            || string.IsNullOrWhiteSpace(deposit.WalletId)
            || !TryParseUsd(deposit.NetAmountUsd ?? deposit.AmountUsd, out var amount))
        {
            return null;
        }

        var observed = ParseTime(deposit.CreatedAt) ?? DateTimeOffset.MinValue;
        return new FundingDepositItem(
            deposit.Id,
            deposit.WalletId,
            SupportedCurrency,
            amount,
            TryParseUsd(deposit.FeeUsd, out var fee) ? fee : 0m,
            true,
            MapDepositState(deposit.Status),
            observed);
    }

    private static FundingDepositReportState MapDepositState(string? status)
        => status?.ToUpperInvariant() switch
        {
            "CONFIRMED" => FundingDepositReportState.Completed,
            "FAILED" => FundingDepositReportState.Failed,
            "REVERSED" => FundingDepositReportState.Reversed,
            _ => FundingDepositReportState.Pending,
        };

    private static FundingPayoutReportState MapTransferState(string? status)
    {
        var normalized = status?.ToUpperInvariant() ?? string.Empty;
        if (normalized.Contains("SUCCEED", StringComparison.Ordinal)
            || normalized.Contains("COMPLET", StringComparison.Ordinal))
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
                || !root.TryGetProperty("id", out var idElement)
                || idElement.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(idElement.GetString())
                || !root.TryGetProperty("event", out var eventElement)
                || eventElement.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(eventElement.GetString()))
            {
                return new FundingWebhookParseResult(FundingWebhookParseStatus.Malformed, null);
            }

            var eventId = idElement.GetString()!;
            var eventName = eventElement.GetString()!;
            var data = root.TryGetProperty("data", out var dataElement)
                && dataElement.ValueKind == JsonValueKind.Object
                ? dataElement
                : default;
            var observedAt = root.TryGetProperty("created_at", out var createdAt)
                ? ParseTime(createdAt) ?? DateTimeOffset.MinValue
                : DateTimeOffset.MinValue;

            switch (eventName)
            {
                case "deposit.confirmed":
                    var deposit = MapWebhookDeposit(data, observedAt);
                    return deposit is null
                        ? new FundingWebhookParseResult(FundingWebhookParseStatus.Malformed, null)
                        : new FundingWebhookParseResult(
                            FundingWebhookParseStatus.Ok,
                            new FundingWebhookEventData(
                                eventId, FundingWebhookKind.Deposit, deposit, null, null, null));
                case "transfer.succeeded":
                case "transfer.failed":
                case "transfer.submitted":
                case "transfer.requires_review":
                    var payout = MapWebhookTransfer(eventName, data);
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

    private static FundingDepositItem? MapWebhookDeposit(JsonElement data, DateTimeOffset observedAt)
    {
        if (data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var depositId = StringProperty(data, "deposit_id");
        var walletId = StringProperty(data, "wallet_id");
        if (string.IsNullOrWhiteSpace(depositId) || string.IsNullOrWhiteSpace(walletId))
        {
            return null;
        }

        var amountText = StringProperty(data, "net_amount_usd") ?? StringProperty(data, "amount_usd");
        if (!TryParseUsd(amountText, out var amount))
        {
            return null;
        }

        var fee = TryParseUsd(StringProperty(data, "fee_usd"), out var parsedFee) ? parsedFee : 0m;
        return new FundingDepositItem(
            depositId,
            walletId,
            SupportedCurrency,
            amount,
            fee,
            true,
            MapDepositState(StringProperty(data, "status") ?? "CONFIRMED"),
            observedAt);
    }

    private static (string Key, FundingPayoutReportState State, string? Detail)? MapWebhookTransfer(
        string eventName,
        JsonElement data)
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
            "transfer.succeeded" => FundingPayoutReportState.Completed,
            "transfer.failed" => FundingPayoutReportState.Failed,
            _ => FundingPayoutReportState.Pending,
        };
        return (reference, state, StringProperty(data, "status"));
    }

    private static string? StringProperty(JsonElement element, string name)
        => element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static string Required(JsonElement element, string name)
        => StringProperty(element, name)
            ?? throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");

    private static void RequireUsd(string currency)
    {
        if (!string.Equals(currency, SupportedCurrency, StringComparison.Ordinal))
        {
            throw new FundingProviderException(FundingProviderFailureKind.NotFound, "currency_unsupported");
        }
    }

    private static bool TryParseUsd(string? text, out decimal value)
    {
        value = 0m;
        return !string.IsNullOrWhiteSpace(text)
            && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static decimal ParseDecimal(string? text)
        => TryParseUsd(text, out var value)
            ? value
            : throw new FundingProviderException(FundingProviderFailureKind.Transient, "response_malformed");

    private static DateTimeOffset? ParseTime(JsonElement element)
        => element.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(
                element.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;

    private static DateTimeOffset? ParseTime(string? text)
        => !string.IsNullOrWhiteSpace(text)
            && DateTimeOffset.TryParse(
                text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;

    private static bool FixedTimeEquals(string supplied, string expected)
    {
        var suppliedBytes = Encoding.ASCII.GetBytes(supplied);
        var expectedBytes = Encoding.ASCII.GetBytes(expected);
        return suppliedBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(suppliedBytes, expectedBytes);
    }
}
