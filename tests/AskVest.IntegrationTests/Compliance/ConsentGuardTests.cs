using System.Net;
using System.Text.Json;
using AskVest.IntegrationTests.Compliance;
using AskVest.IntegrationTests.Identity;
using AskVest.IntegrationTests.Infrastructure;
using AskVest.Modules.Compliance.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Compliance;

/// <summary>
/// The purchase-scoped consent guard Phase 12 calls before a real-money
/// buy. Documents scoped RequiredFor "purchase" never appear in route
/// eligibility; only this guard enforces them.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ConsentGuardTests(PostgresFixture fixture) : IAsyncLifetime
{
    private const string IssuerTermsType = "issuer_terms:issuer-a";
    private const string IssuerTermsHash = "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff";

    private AuthApiFactory _factory = null!;

    public async ValueTask InitializeAsync()
    {
        var settings = new Dictionary<string, string?>(ComplianceTestUsers.Settings())
        {
            ["Compliance:Documents:5:Type"] = IssuerTermsType,
            ["Compliance:Documents:5:Version"] = "v1",
            ["Compliance:Documents:5:Url"] = "https://issuer.example.com/terms",
            ["Compliance:Documents:5:Sha256"] = IssuerTermsHash,
            ["Compliance:Documents:5:RequiredFor"] = "purchase",
        };
        _factory = ComplianceTestUsers.CreateFactory(fixture, settings);
        _factory.CreateClient();
        await Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task<(string Token, Guid UserId)> VerifiedUserAsync()
    {
        var token = await ComplianceTestUsers.CreateVerifiedUserAsync(_factory);
        var payload = token.Split('.')[1];
        var json = JsonDocument.Parse(Convert.FromBase64String(Pad(payload))).RootElement;
        return (token, json.GetProperty("sub").GetGuid());
    }

    private async Task<AskVest.SharedKernel.Result> GuardAsync(Guid userId, params string[] types)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var guard = scope.ServiceProvider.GetRequiredService<IConsentGuard>();
        return await guard.EnsureAcceptedAsync(userId, types, TestContext.Current.CancellationToken);
    }

    private static string Pad(string value)
        => value.Replace('-', '+').Replace('_', '/') + new string('=', (4 - value.Length % 4) % 4);

    [Fact]
    public async Task Guard_Refuses_Until_Purchase_Documents_Are_Accepted()
    {
        var (token, userId) = await VerifiedUserAsync();
        var client = _factory.CreateClient();

        var missing = await GuardAsync(userId, IssuerTermsType);
        missing.IsFailure.ShouldBeTrue();
        missing.Error!.Code.ShouldBe("compliance.not_eligible");

        // Purchase-scoped documents never block practice or real eligibility.
        using var eligibility = await client.SendAsync(
            ComplianceTestUsers.Get("/api/v1/compliance/eligibility").Auth(token),
            TestContext.Current.CancellationToken);
        eligibility.StatusCode.ShouldBe(HttpStatusCode.OK);
        var blockers = (await ComplianceTestUsers.DataAsync(eligibility))
            .GetProperty("blockers");
        blockers.GetRawText().ShouldNotContain(IssuerTermsType);

        using var accept = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/compliance/consents", new
            {
                documents = new[]
                {
                    new { type = IssuerTermsType, version = "v1", sha256 = IssuerTermsHash },
                },
            }).Auth(token),
            TestContext.Current.CancellationToken);
        accept.StatusCode.ShouldBe(HttpStatusCode.OK);

        var accepted = await GuardAsync(userId, IssuerTermsType);
        accepted.IsSuccess.ShouldBeTrue();

        var empty = await GuardAsync(userId);
        empty.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Guard_Treats_Unconfigured_And_Superseded_Documents_As_Missing()
    {
        var (token, userId) = await VerifiedUserAsync();
        var client = _factory.CreateClient();

        var unconfigured = await GuardAsync(userId, "issuer_terms:issuer-b");
        unconfigured.IsFailure.ShouldBeTrue();
        unconfigured.Error!.Code.ShouldBe("compliance.not_eligible");

        using var accept = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/compliance/consents", new
            {
                documents = new[]
                {
                    new { type = IssuerTermsType, version = "v1", sha256 = IssuerTermsHash },
                },
            }).Auth(token),
            TestContext.Current.CancellationToken);
        accept.StatusCode.ShouldBe(HttpStatusCode.OK);

        // A new configured version supersedes the recorded acceptance.
        var bumpedSettings = new Dictionary<string, string?>(ComplianceTestUsers.Settings())
        {
            ["Compliance:Documents:5:Type"] = IssuerTermsType,
            ["Compliance:Documents:5:Version"] = "v2",
            ["Compliance:Documents:5:Url"] = "https://issuer.example.com/terms",
            ["Compliance:Documents:5:Sha256"] = IssuerTermsHash,
            ["Compliance:Documents:5:RequiredFor"] = "purchase",
        };
        await using var bumped = ComplianceTestUsers.CreateFactory(fixture, bumpedSettings);
        await using var scope = bumped.Services.CreateAsyncScope();
        var guard = scope.ServiceProvider.GetRequiredService<IConsentGuard>();
        var superseded = await guard.EnsureAcceptedAsync(
            userId, [IssuerTermsType], TestContext.Current.CancellationToken);
        superseded.IsFailure.ShouldBeTrue();
        superseded.Error!.Code.ShouldBe("compliance.not_eligible");
    }
}
