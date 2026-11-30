using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AskVest.IntegrationTests.Compliance;
using AskVest.IntegrationTests.Identity;
using AskVest.IntegrationTests.Infrastructure;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Ledger;

[Collection(PostgresCollectionDefinition.Name)]
public sealed class DisplayFxApiTests(PostgresFixture fixture) : IAsyncLifetime
{
    private AuthApiFactory _factory = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new AuthApiFactory(
            fixture.AppConnectionString,
            new Dictionary<string, string?>
            {
                ["DisplayFx:Rates:USD_NGN"] = "1600",
                ["DisplayFx:Rates:USD_GHS"] = "15.5",
                ["DisplayFx:Rates:bad-key"] = "10",
                ["DisplayFx:Rates:USD_NGN_X"] = "1",
            });
        _factory.CreateClient();
        await Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task Fx_rates_returns_configured_pairs_and_identities()
    {
        var client = _factory.CreateClient();
        var token = await ComplianceTestUsers.CreateVerifiedUserAsync(_factory);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/v1/fx/rates", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var rates = json.GetProperty("data").EnumerateArray().ToList();
        rates.ShouldContain(r =>
            r.GetProperty("from").GetString() == "USD"
            && r.GetProperty("to").GetString() == "NGN"
            && r.GetProperty("rate").GetString() == "1600");
        rates.ShouldContain(r =>
            r.GetProperty("from").GetString() == "USD"
            && r.GetProperty("to").GetString() == "GHS"
            && r.GetProperty("rate").GetString() == "15.5");
        rates.ShouldContain(r =>
            r.GetProperty("from").GetString() == "USD"
            && r.GetProperty("to").GetString() == "USD"
            && r.GetProperty("rate").GetString() == "1");
        rates.ShouldNotContain(r => r.GetProperty("to").GetString() == "NGN_X");
    }

    [Fact]
    public async Task Fx_rates_requires_authentication()
    {
        var client = _factory.CreateClient();
        using var response = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Get, new Uri("/api/v1/fx/rates", UriKind.Relative)),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
