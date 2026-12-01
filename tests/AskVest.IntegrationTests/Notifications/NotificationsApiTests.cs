using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AskVest.IntegrationTests.Compliance;
using AskVest.IntegrationTests.Identity;
using AskVest.IntegrationTests.Infrastructure;
using AskVest.Modules.Notifications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Notifications;

[Collection(PostgresCollectionDefinition.Name)]
public sealed class NotificationsApiTests(PostgresFixture fixture) : IAsyncLifetime
{
    private AuthApiFactory _factory = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = ComplianceTestUsers.CreateFactory(fixture, ComplianceTestUsers.Settings());
        _factory.CreateClient();
        await Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private HttpClient Client() => _factory.CreateClient();

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
        => await ComplianceTestUsers.DataAsync(response);

    private async Task<string> UserAsync()
        => await ComplianceTestUsers.CreateVerifiedUserAsync(_factory);

    private async Task NotifyAsync(Guid userId, string dedupeKey, string category = NotificationCategories.Funding)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var notifications = scope.ServiceProvider.GetRequiredService<INotifications>();
        var result = await notifications.NotifyAsync(new NotificationRequest(
            userId, "deposit_credited", category, NotificationBooks.Real,
            "Deposit completed", "Your deposit was credited to your account.",
            "FundingDeposit", Guid.CreateVersion7().ToString("N"), dedupeKey),
            TestContext.Current.CancellationToken);
        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
    }

    [Fact]
    public async Task Feed_UnreadCount_MarkRead_And_MarkAll_Work()
    {
        var token = await UserAsync();
        var userId = UserIdAsync(token);
        await NotifyAsync(userId, $"t1-{Guid.CreateVersion7():N}");
        await NotifyAsync(userId, $"t2-{Guid.CreateVersion7():N}", NotificationCategories.Trading);

        var feed = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications?limit=1").Auth(token),
            TestContext.Current.CancellationToken);
        feed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var feedData = await DataAsync(feed);
        feedData.GetProperty("items").GetArrayLength().ShouldBe(1);
        feedData.GetProperty("hasMore").GetBoolean().ShouldBeTrue();
        feedData.GetProperty("unreadCount").GetInt32().ShouldBe(2);
        var firstId = feedData.GetProperty("items")[0].GetProperty("id").GetGuid();
        var cursor = feedData.GetProperty("nextCursor").GetString();
        cursor.ShouldNotBeNullOrWhiteSpace();

        var page2 = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"/api/v1/notifications?limit=1&cursor={cursor}").Auth(token),
            TestContext.Current.CancellationToken);
        page2.StatusCode.ShouldBe(HttpStatusCode.OK);
        var page2Data = await DataAsync(page2);
        page2Data.GetProperty("items").GetArrayLength().ShouldBe(1);
        page2Data.GetProperty("hasMore").GetBoolean().ShouldBeFalse();
        page2Data.GetProperty("items")[0].GetProperty("id").GetGuid().ShouldNotBe(firstId);

        var unread = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications?unread=true").Auth(token),
            TestContext.Current.CancellationToken);
        (await DataAsync(unread)).GetProperty("items").GetArrayLength().ShouldBe(2);

        var count = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications/unread-count").Auth(token),
            TestContext.Current.CancellationToken);
        (await DataAsync(count)).GetProperty("unreadCount").GetInt32().ShouldBe(2);

        var mark = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Post, $"/api/v1/notifications/{firstId}/read").Auth(token),
            TestContext.Current.CancellationToken);
        mark.StatusCode.ShouldBe(HttpStatusCode.OK);
        var count2 = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications/unread-count").Auth(token),
            TestContext.Current.CancellationToken);
        (await DataAsync(count2)).GetProperty("unreadCount").GetInt32().ShouldBe(1);

        var all = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Post, "/api/v1/notifications/read-all").Auth(token),
            TestContext.Current.CancellationToken);
        all.StatusCode.ShouldBe(HttpStatusCode.OK);
        var count3 = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications/unread-count").Auth(token),
            TestContext.Current.CancellationToken);
        (await DataAsync(count3)).GetProperty("unreadCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task Notifications_Are_Owner_Scoped()
    {
        var tokenA = await UserAsync();
        var tokenB = await UserAsync();
        var userA = UserIdAsync(tokenA);
        await NotifyAsync(userA, $"iso-{Guid.CreateVersion7():N}");

        var feedB = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications").Auth(tokenB),
            TestContext.Current.CancellationToken);
        (await DataAsync(feedB)).GetProperty("items").GetArrayLength().ShouldBe(0);

        var feedA = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications").Auth(tokenA),
            TestContext.Current.CancellationToken);
        var items = (await DataAsync(feedA)).GetProperty("items");
        var id = items[0].GetProperty("id").GetGuid();
        var markB = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Post, $"/api/v1/notifications/{id}/read").Auth(tokenB),
            TestContext.Current.CancellationToken);
        markB.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Duplicate_DedupeKey_Produces_One_Notification()
    {
        var token = await UserAsync();
        var userId = UserIdAsync(token);
        var key = $"dup-{Guid.CreateVersion7():N}";
        await NotifyAsync(userId, key);
        await NotifyAsync(userId, key);

        var feed = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications").Auth(token),
            TestContext.Current.CancellationToken);
        (await DataAsync(feed)).GetProperty("items").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task Preferences_Default_On_And_Security_Cannot_Be_Disabled()
    {
        var token = await UserAsync();
        var get = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications/preferences").Auth(token),
            TestContext.Current.CancellationToken);
        get.StatusCode.ShouldBe(HttpStatusCode.OK);
        var prefs = (await DataAsync(get)).GetProperty("preferences");
        prefs.GetArrayLength().ShouldBe(5);
        prefs.EnumerateArray().ShouldAllBe(item => item.GetProperty("enabled").GetBoolean());

        var disableSecurity = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Put, "/api/v1/notifications/preferences")
            {
                Content = JsonContent.Create(new { preferences = new[] { new { category = "security", enabled = false } } }),
            }.Auth(token),
            TestContext.Current.CancellationToken);
        disableSecurity.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var disableFunding = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Put, "/api/v1/notifications/preferences")
            {
                Content = JsonContent.Create(new { preferences = new[] { new { category = "funding", enabled = false } } }),
            }.Auth(token),
            TestContext.Current.CancellationToken);
        disableFunding.StatusCode.ShouldBe(HttpStatusCode.OK);

        var after = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/notifications/preferences").Auth(token),
            TestContext.Current.CancellationToken);
        var afterPrefs = (await DataAsync(after)).GetProperty("preferences");
        afterPrefs.EnumerateArray().Single(item => item.GetProperty("category").GetString() == "funding")
            .GetProperty("enabled").GetBoolean().ShouldBeFalse();
        afterPrefs.EnumerateArray().Single(item => item.GetProperty("category").GetString() == "security")
            .GetProperty("enabled").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Support_Tickets_Create_List_And_Get()
    {
        var token = await UserAsync();
        var created = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Post, "/api/v1/support/tickets")
            {
                Content = JsonContent.Create(new { category = "funding", message = "Where is my deposit?" }),
                Headers = { { "Idempotency-Key", $"ticket-{Guid.CreateVersion7():N}" } },
            }.Auth(token),
            TestContext.Current.CancellationToken);
        created.StatusCode.ShouldBe(HttpStatusCode.OK);
        var ticket = await DataAsync(created);
        ticket.GetProperty("status").GetString().ShouldBe("open");
        var ticketId = ticket.GetProperty("id").GetGuid();

        var list = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, "/api/v1/support/tickets").Auth(token),
            TestContext.Current.CancellationToken);
        (await DataAsync(list)).GetProperty("items").GetArrayLength().ShouldBe(1);

        var detail = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"/api/v1/support/tickets/{ticketId}").Auth(token),
            TestContext.Current.CancellationToken);
        detail.StatusCode.ShouldBe(HttpStatusCode.OK);

        var tokenB = await UserAsync();
        var detailB = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Get, $"/api/v1/support/tickets/{ticketId}").Auth(tokenB),
            TestContext.Current.CancellationToken);
        detailB.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var invalid = await Client().SendAsync(
            new HttpRequestMessage(HttpMethod.Post, "/api/v1/support/tickets")
            {
                Content = JsonContent.Create(new { category = "bogus", message = "hi" }),
                Headers = { { "Idempotency-Key", $"ticket-{Guid.CreateVersion7():N}" } },
            }.Auth(token),
            TestContext.Current.CancellationToken);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private static Guid UserIdAsync(string token)
    {
        var handler = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler();
        var sub = handler.ReadJwtToken(token).Subject;
        return Guid.Parse(sub);
    }
}
