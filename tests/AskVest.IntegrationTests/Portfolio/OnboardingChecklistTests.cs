using System.Net;
using System.Text.Json;
using AskVest.IntegrationTests.Catalog;
using AskVest.IntegrationTests.Compliance;
using AskVest.IntegrationTests.Identity;
using AskVest.IntegrationTests.Infrastructure;
using AskVest.Modules.Catalog.Import.Data;
using AskVest.Modules.Compliance.Contracts;
using AskVest.Modules.Compliance.Persistence;
using AskVest.Modules.Compliance.Providers;
using AskVest.Modules.Funding.Domain;
using AskVest.Modules.Funding.Persistence;
using AskVest.Modules.Funding.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Portfolio;

[Collection(PostgresCollectionDefinition.Name)]
public sealed class OnboardingChecklistTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string WebhookSecret = "test-kyc-webhook-secret-0123456789abcdef";

    private AuthApiFactory _factory = null!;
    private string _instrumentId = null!;

    public async ValueTask InitializeAsync()
    {
        var suffix = CatalogImportTestData.Suffix();
        _instrumentId = $"instr-oc-{suffix}";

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
        var issuers = new[] { CatalogImportTestData.Issuer("issuer-oc") };
        var instruments = new[]
        {
            CatalogImportTestData.Instrument(_instrumentId, null) with
            {
                Symbol = $"OC{suffix[..4]}",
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

    private static Guid UserIdFromToken(string token)
    {
        var payload = token.Split('.')[1];
        var padded = payload.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        using var document = JsonDocument.Parse(Convert.FromBase64String(padded));
        return Guid.Parse(document.RootElement.GetProperty("sub").GetString()!);
    }

    private static string StepStatus(JsonElement checklist, string id)
    {
        foreach (var step in checklist.GetProperty("steps").EnumerateArray())
        {
            if (step.GetProperty("id").GetString() == id)
            {
                return step.GetProperty("status").GetString()!;
            }
        }

        throw new InvalidOperationException($"Step {id} missing.");
    }

    private static int Completed(JsonElement checklist)
        => checklist.GetProperty("completed").GetInt32();

    private static async Task<JsonElement> ChecklistAsync(HttpClient client, string token)
    {
        using var response = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/onboarding/checklist").Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await DataAsync(response);
    }

    private static async Task<JsonElement> KycStatusAsync(HttpClient client, string token)
    {
        using var response = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/compliance/kyc/status").Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await DataAsync(response);
    }

    private static async Task<string> KycReferenceAsync(HttpClient client, string token)
    {
        using var start = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/compliance/kyc/start", new { }).Auth(token),
            TestContext.Current.CancellationToken);
        start.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await DataAsync(start)).GetProperty("providerReference").GetString()!;
    }

    private static async Task KycWebhookAsync(
        HttpClient client, string reference, string outcome, string? rejectionCode = null)
    {
        var fields = new Dictionary<string, string?>
        {
            ["eventId"] = $"evt-{Guid.CreateVersion7():N}",
            ["providerReference"] = reference,
            ["outcome"] = outcome,
        };
        if (outcome == "approved")
        {
            fields["verifiedCountry"] = "NG";
            fields["fullName"] = "Checklist User";
            fields["dateOfBirth"] = "1990-04-12";
        }
        else
        {
            fields["rejectionCode"] = rejectionCode ?? "document_unreadable";
        }

        var body = JsonSerializer.Serialize(fields);
        var timestamp = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds().ToString();
        using var webhook = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/webhooks/kyc/fake", UriKind.Relative))
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        webhook.Headers.Add("X-Webhook-Timestamp", timestamp);
        webhook.Headers.Add("X-Webhook-Signature", FakeKycProvider.Signature(timestamp, body, WebhookSecret));
        using var response = await client.SendAsync(webhook, TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private async Task<string> RealConsentedUserAsync(HttpClient client)
    {
        var token = await ComplianceTestUsers.CreateVerifiedUserAsync(_factory);
        await ComplianceTestUsers.AcceptDocumentsAsync(client, token, ComplianceTestUsers.AllDocuments);
        await ComplianceTestUsers.SetCountryAsync(client, token, "NG");
        return token;
    }

    private async Task SeedCreditedDepositAsync(Guid userId)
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
            Currency = "USD",
            Amount = 100m,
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
    public async Task Checklist_Derives_Every_Step_From_Real_State()
    {
        var client = Client();
        var token = await ComplianceTestUsers.CreateVerifiedUserAsync(_factory);
        var userId = UserIdFromToken(token);

        var fresh = await ChecklistAsync(client, token);
        Completed(fresh).ShouldBe(1);
        fresh.GetProperty("total").GetInt32().ShouldBe(4);
        StepStatus(fresh, "create_account").ShouldBe("done");
        StepStatus(fresh, "verify_identity").ShouldBe("pending");
        StepStatus(fresh, "add_money").ShouldBe("locked");
        StepStatus(fresh, "first_investment").ShouldBe("pending");

        var status = await KycStatusAsync(client, token);
        status.GetProperty("status").GetString().ShouldBe("not_started");
        status.GetProperty("attemptsRemaining").GetInt32().ShouldBe(3);

        var guardCheck = await EnsureGuardFailsAsync(userId);
        guardCheck.ShouldBe("compliance.identity_verification_required");
    }

    private async Task<string> EnsureGuardFailsAsync(Guid userId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider
            .GetRequiredService<IRealMoneyGuard>()
            .EnsureIdentityVerifiedAsync(userId, TestContext.Current.CancellationToken);
        result.IsFailure.ShouldBeTrue();
        return result.Error!.Code;
    }

    [Fact]
    public async Task Checklist_Approves_Verification_Then_Funding_And_Investment()
    {
        var client = Client();
        var token = await RealConsentedUserAsync(client);
        var userId = UserIdFromToken(token);

        var reference = await KycReferenceAsync(client, token);
        var inReview = await KycStatusAsync(client, token);
        inReview.GetProperty("status").GetString().ShouldBe("in_review");
        inReview.GetProperty("attemptsUsed").GetInt32().ShouldBe(1);
        inReview.GetProperty("attemptsRemaining").GetInt32().ShouldBe(2);

        await KycWebhookAsync(client, reference, "approved");
        var approved = await KycStatusAsync(client, token);
        approved.GetProperty("status").GetString().ShouldBe("approved");
        approved.GetProperty("expiresAt").ValueKind.ShouldBe(JsonValueKind.String);

        var afterKyc = await ChecklistAsync(client, token);
        Completed(afterKyc).ShouldBe(2);
        StepStatus(afterKyc, "verify_identity").ShouldBe("done");
        StepStatus(afterKyc, "add_money").ShouldBe("pending");

        await SeedCreditedDepositAsync(userId);
        var afterDeposit = await ChecklistAsync(client, token);
        StepStatus(afterDeposit, "add_money").ShouldBe("done");
        Completed(afterDeposit).ShouldBe(3);

        using var probe = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/diagnostics/marketdata-scenario", new { scenario = "normal" })
                .Auth(token),
            TestContext.Current.CancellationToken);
        probe.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var account = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/practice/account", new { }).Auth(token),
            TestContext.Current.CancellationToken);
        account.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var order = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/practice/orders",
                new { instrumentId = _instrumentId, side = "buy", type = "market", amount = "50" },
                $"oc-buy-{Guid.CreateVersion7():N}").Auth(token),
            TestContext.Current.CancellationToken);
        order.StatusCode.ShouldBe(HttpStatusCode.OK);

        var final = await ChecklistAsync(client, token);
        Completed(final).ShouldBe(4);
        StepStatus(final, "first_investment").ShouldBe("done");

        await using var scope = _factory.Services.CreateAsyncScope();
        var guard = scope.ServiceProvider.GetRequiredService<IRealMoneyGuard>();
        (await guard.EnsureIdentityVerifiedAsync(
            userId, TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Rejected_Verification_Exposes_Reason_And_Keeps_Step_Pending()
    {
        var client = Client();
        var token = await RealConsentedUserAsync(client);
        var userId = UserIdFromToken(token);

        var reference = await KycReferenceAsync(client, token);
        await KycWebhookAsync(client, reference, "rejected", "blurry_document");

        var status = await KycStatusAsync(client, token);
        status.GetProperty("status").GetString().ShouldBe("rejected");
        status.GetProperty("rejectionCode").GetString().ShouldBe("blurry_document");

        var checklist = await ChecklistAsync(client, token);
        StepStatus(checklist, "verify_identity").ShouldBe("pending");
        StepStatus(checklist, "add_money").ShouldBe("locked");

        (await EnsureGuardFailsAsync(userId))
            .ShouldBe("compliance.identity_verification_required");
    }

    [Fact]
    public async Task Expired_Approval_Reports_Expired_And_Fails_The_Guard()
    {
        var client = Client();
        var token = await RealConsentedUserAsync(client);
        var userId = UserIdFromToken(token);

        var reference = await KycReferenceAsync(client, token);
        await KycWebhookAsync(client, reference, "approved");
        (await KycStatusAsync(client, token)).GetProperty("status").GetString().ShouldBe("approved");

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ComplianceDbContext>();
            var profile = await db.ComplianceProfiles
                .FirstAsync(p => p.UserId == userId, TestContext.Current.CancellationToken);
            profile.ExpiresAt = TimeProvider.System.GetUtcNow().AddDays(-1);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var status = await KycStatusAsync(client, token);
        status.GetProperty("status").GetString().ShouldBe("expired");
        var checklist = await ChecklistAsync(client, token);
        StepStatus(checklist, "verify_identity").ShouldBe("pending");
        (await EnsureGuardFailsAsync(userId))
            .ShouldBe("compliance.identity_verification_required");
    }
}
