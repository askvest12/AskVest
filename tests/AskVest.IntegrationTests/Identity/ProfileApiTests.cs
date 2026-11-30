using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using AskVest.IntegrationTests.Infrastructure;
using AskVest.Modules.Identity.Messaging;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Identity;

[Collection(PostgresCollectionDefinition.Name)]
public sealed class ProfileApiTests(PostgresFixture fixture) : IAsyncLifetime
{
    private AuthApiFactory _factory = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new AuthApiFactory(fixture.AppConnectionString);
        _factory.CreateClient();
        await Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private HttpClient Client() => _factory.CreateClient();

    private static string NewEmail() => $"profile-{Guid.CreateVersion7():N}@example.com";

    private const string GoodPassword = "CorrectHorse9";

    private static object Device(string id) => new
    {
        installationId = id,
        platform = "android",
        deviceName = "Test Phone",
        appVersion = "1.0.0",
    };

    private static HttpRequestMessage Post(string path, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative))
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("Idempotency-Key", $"k-{Guid.CreateVersion7():N}");
        return request;
    }

    private static HttpRequestMessage Send(HttpMethod method, string path, string? token = null, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = content };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    private static HttpRequestMessage Json(HttpMethod method, string path, object body, string token)
    {
        var request = Send(method, path, token, JsonContent.Create(body));
        return request;
    }

    private async Task<EmailMessage> WaitForEmailAsync(string to, int skip = 0)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(30);
        while (TimeProvider.System.GetUtcNow() < deadline)
        {
            var matches = _factory.Emails.Sent.Where(m => m.To == to).ToList();
            if (matches.Count > skip)
            {
                return matches[^1];
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException($"No email captured for {to}.");
    }

    private static string ExtractCode(EmailMessage email)
    {
        var match = Regex.Match(email.TextBody, @"code is (\d{6})");
        match.Success.ShouldBeTrue();
        return match.Groups[1].Value;
    }

    private async Task<string> ActivateAndLoginAsync(HttpClient client, string email)
    {
        using var signUp = await client.SendAsync(
            Post("/api/v1/auth/sign-up", new { email, password = GoodPassword }),
            TestContext.Current.CancellationToken);
        signUp.StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = ExtractCode(await WaitForEmailAsync(email));
        using var verify = await client.SendAsync(
            Post("/api/v1/auth/verify-email", new { email, code }),
            TestContext.Current.CancellationToken);
        verify.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var login = await client.SendAsync(
            Post("/api/v1/auth/login", new { email, password = GoodPassword, device = Device("device-1") }),
            TestContext.Current.CancellationToken);
        var json = await login.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var data = json.GetProperty("data");
        if (data.GetProperty("result").GetString() == "device_verification_required")
        {
            var challengeId = data.GetProperty("challengeId").GetGuid();
            var deviceEmail = await WaitForEmailAsync(email, 1);
            var deviceCode = ExtractCode(deviceEmail);
            using var verifyDevice = await client.SendAsync(
                Post("/api/v1/auth/verify-device", new { challengeId, code = deviceCode }),
                TestContext.Current.CancellationToken);
            var verified = await verifyDevice.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            data = verified.GetProperty("data");
        }

        data.GetProperty("result").GetString().ShouldBe("authenticated");
        return data.GetProperty("accessToken").GetString()!;
    }

    private static async Task<JsonElement> ReadDataAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return json.GetProperty("data");
    }

    [Fact]
    public async Task Profile_update_round_trips_through_me()
    {
        var client = Client();
        var email = NewEmail();
        var token = await ActivateAndLoginAsync(client, email);

        using var update = await client.SendAsync(
            Json(HttpMethod.Put, "/api/v1/account/me", new
            {
                fullName = "Ada Lovelace",
                firstName = "Ada",
                lastName = "Lovelace",
                hideBalance = true,
                baseCurrency = "ngn",
                preferredMode = "practice",
            }, token),
            TestContext.Current.CancellationToken);
        update.StatusCode.ShouldBe(HttpStatusCode.OK);
        var updated = await ReadDataAsync(update);
        updated.GetProperty("fullName").GetString().ShouldBe("Ada Lovelace");
        updated.GetProperty("hideBalance").GetBoolean().ShouldBeTrue();
        updated.GetProperty("baseCurrency").GetString().ShouldBe("NGN");
        updated.GetProperty("preferredMode").GetString().ShouldBe("practice");

        using var me = await client.SendAsync(
            Send(HttpMethod.Get, "/api/v1/account/me", token), TestContext.Current.CancellationToken);
        var profile = await ReadDataAsync(me);
        profile.GetProperty("firstName").GetString().ShouldBe("Ada");
        profile.GetProperty("lastName").GetString().ShouldBe("Lovelace");
        profile.GetProperty("avatarPath").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Profile_update_rejects_invalid_values()
    {
        var client = Client();
        var token = await ActivateAndLoginAsync(client, NewEmail());

        foreach (var body in new object[]
        {
            new { preferredMode = "sideways" },
            new { baseCurrency = "TOOLONG" },
            new { firstName = "Bad<script>" },
        })
        {
            using var response = await client.SendAsync(
                Json(HttpMethod.Put, "/api/v1/account/me", body, token), TestContext.Current.CancellationToken);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            json.GetProperty("error").GetProperty("code").GetString().ShouldBe("validation.failed");
        }
    }

    [Fact]
    public async Task Avatar_upload_download_and_remove()
    {
        var client = Client();
        var token = await ActivateAndLoginAsync(client, NewEmail());
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };

        using var upload = await client.SendAsync(
            Send(HttpMethod.Put, "/api/v1/account/me/avatar", token,
                new ByteArrayContent(png) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } }),
            TestContext.Current.CancellationToken);
        upload.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var me = await client.SendAsync(
            Send(HttpMethod.Get, "/api/v1/account/me", token), TestContext.Current.CancellationToken);
        var profile = await ReadDataAsync(me);
        profile.GetProperty("avatarPath").GetString().ShouldBe("/api/v1/account/me/avatar");

        using var download = await client.SendAsync(
            Send(HttpMethod.Get, "/api/v1/account/me/avatar", token), TestContext.Current.CancellationToken);
        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        download.Content.Headers.ContentType!.MediaType.ShouldBe("image/png");
        (await download.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken))
            .ShouldBe(png);

        using var remove = await client.SendAsync(
            Send(HttpMethod.Delete, "/api/v1/account/me/avatar", token), TestContext.Current.CancellationToken);
        remove.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var gone = await client.SendAsync(
            Send(HttpMethod.Get, "/api/v1/account/me/avatar", token), TestContext.Current.CancellationToken);
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Avatar_rejects_wrong_type_oversize_and_bad_signature()
    {
        var client = Client();
        var token = await ActivateAndLoginAsync(client, NewEmail());

        using var wrongType = await client.SendAsync(
            Send(HttpMethod.Put, "/api/v1/account/me/avatar", token,
                new ByteArrayContent(new byte[] { 1, 2, 3 }) { Headers = { ContentType = new MediaTypeHeaderValue("text/plain") } }),
            TestContext.Current.CancellationToken);
        wrongType.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var fakePng = new byte[300 * 1024];
        fakePng[0] = 0x89; fakePng[1] = 0x50; fakePng[2] = 0x4E; fakePng[3] = 0x47;
        using var oversize = await client.SendAsync(
            Send(HttpMethod.Put, "/api/v1/account/me/avatar", token,
                new ByteArrayContent(fakePng) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } }),
            TestContext.Current.CancellationToken);
        oversize.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);

        var badSignature = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        using var spoofed = await client.SendAsync(
            Send(HttpMethod.Put, "/api/v1/account/me/avatar", token,
                new ByteArrayContent(badSignature) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } }),
            TestContext.Current.CancellationToken);
        spoofed.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Profile_endpoints_require_authentication()
    {
        var client = Client();
        foreach (var (method, path, content) in new (HttpMethod, string, HttpContent?)[]
        {
            (HttpMethod.Put, "/api/v1/account/me", JsonContent.Create(new { fullName = "x" })),
            (HttpMethod.Put, "/api/v1/account/me/avatar", new ByteArrayContent(new byte[] { 1 })),
            (HttpMethod.Get, "/api/v1/account/me/avatar", null),
            (HttpMethod.Delete, "/api/v1/account/me/avatar", null),
        })
        {
            using var response = await client.SendAsync(
                Send(method, path, content: content), TestContext.Current.CancellationToken);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }
    }
}
