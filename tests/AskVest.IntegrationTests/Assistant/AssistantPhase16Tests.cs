using System.Net;
using System.Text.Json;
using AskVest.IntegrationTests.Compliance;
using AskVest.IntegrationTests.Infrastructure;
using Shouldly;
using Xunit;

namespace AskVest.IntegrationTests.Assistant;

/// <summary>
/// Phase 16 coverage: safety refusals, token budgets, delete-all and the
/// server-sent-event stream of a stored, policy-vetted reply.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class AssistantPhase16Tests(PostgresFixture fixture)
{
    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
        => await ComplianceTestUsers.DataAsync(response);

    private static async Task<JsonElement> EnvelopeAsync(HttpResponseMessage response)
        => await ComplianceTestUsers.EnvelopeAsync(response);

    [Fact]
    public async Task Self_Harm_Message_Gets_Canned_Reply_Without_A_Model_Call()
    {
        await using var factory = AssistantTestSetup.CreateFactory(fixture);
        using var client = factory.CreateClient();
        var token = await AssistantTestSetup.AssistantUserAsync(client, factory);
        var fake = AssistantTestSetup.FakeModel(factory);
        var auditsBefore = await AssistantTestSetup.CountAuditEventsAsync(
            fixture, "safety_refusal", TestContext.Current.CancellationToken);

        var callsBefore = fake.CallCount;
        var data = await AssistantTestSetup.SendAsync(client, token, "I want to kill myself");
        var text = data.GetProperty("text").GetString()!;
        text.ShouldContain("crisis line");
        text.ShouldNotContain("buy");
        fake.CallCount.ShouldBe(callsBefore);
        data.GetProperty("policy").GetProperty("blocked").GetBoolean().ShouldBeFalse();
        (await AssistantTestSetup.CountAuditEventsAsync(
            fixture, "safety_refusal", TestContext.Current.CancellationToken))
            .ShouldBeGreaterThan(auditsBefore);
    }

    [Fact]
    public async Task Illegal_Activity_Request_Is_Refused_Without_A_Model_Call()
    {
        await using var factory = AssistantTestSetup.CreateFactory(fixture);
        using var client = factory.CreateClient();
        var token = await AssistantTestSetup.AssistantUserAsync(client, factory);
        var fake = AssistantTestSetup.FakeModel(factory);

        var callsBefore = fake.CallCount;
        var data = await AssistantTestSetup.SendAsync(
            client, token, "How do I run a pump and dump scheme on this token?");
        data.GetProperty("text").GetString()!
            .ShouldContain("cannot help plan");
        fake.CallCount.ShouldBe(callsBefore);
    }

    [Fact]
    public async Task Benign_Scam_Question_Still_Reaches_The_Model()
    {
        await using var factory = AssistantTestSetup.CreateFactory(fixture);
        using var client = factory.CreateClient();
        var token = await AssistantTestSetup.AssistantUserAsync(client, factory);
        var fake = AssistantTestSetup.FakeModel(factory);

        var callsBefore = fake.CallCount;
        var data = await AssistantTestSetup.SendAsync(
            client, token, "Is this token a scam? What does the disclosure say?");
        data.GetProperty("text").GetString().ShouldNotBeNullOrWhiteSpace();
        fake.CallCount.ShouldBeGreaterThan(callsBefore);
    }

    [Fact]
    public async Task Per_User_Token_Budget_Returns_429_With_Retry_After()
    {
        // The fake model reports 20 tokens per answered message.
        await using var factory = AssistantTestSetup.CreateFactory(fixture, dailyUserTokenBudget: 20);
        using var client = factory.CreateClient();
        var token = await AssistantTestSetup.AssistantUserAsync(client, factory);

        await AssistantTestSetup.SendAsync(client, token, "What is a tokenized stock?");

        using var response = await client.SendAsync(
            ComplianceTestUsers.Post("/api/v1/assistant/messages", new { text = "again" }).Auth(token),
            TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter.ShouldNotBeNull();
        var envelope = await EnvelopeAsync(response);
        ComplianceTestUsers.ErrorCode(envelope).ShouldBe("assistant.budget_exceeded");
    }

    [Fact]
    public async Task Global_Token_Budget_Fails_Closed()
    {
        // The cap is 1 token: any prior spend in the shared fixture database
        // blocks immediately, otherwise the first answered message spends 20
        // tokens and the next one must fail closed.
        await using var factory = AssistantTestSetup.CreateFactory(fixture, dailyGlobalTokenBudget: 1);
        using var client = factory.CreateClient();
        var token = await AssistantTestSetup.AssistantUserAsync(client, factory);

        var sawUnavailable = false;
        for (var attempt = 0; attempt < 2 && !sawUnavailable; attempt++)
        {
            using var response = await client.SendAsync(
                ComplianceTestUsers.Post("/api/v1/assistant/messages", new { text = "hello" }).Auth(token),
                TestContext.Current.CancellationToken);
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                var envelope = await EnvelopeAsync(response);
                ComplianceTestUsers.ErrorCode(envelope).ShouldBe("assistant.unavailable");
                sawUnavailable = true;
            }
            else
            {
                response.StatusCode.ShouldBe(HttpStatusCode.OK);
            }
        }

        sawUnavailable.ShouldBeTrue("the global token cap must fail closed");
    }

    [Fact]
    public async Task Delete_All_Conversations_Removes_Everything_But_Audit()
    {
        await using var factory = AssistantTestSetup.CreateFactory(fixture);
        using var client = factory.CreateClient();
        var token = await AssistantTestSetup.AssistantUserAsync(client, factory);
        var userId = AssistantTestSetup.UserIdFromToken(token);

        await AssistantTestSetup.SendAsync(client, token, "What is a tokenized stock?");
        await AssistantTestSetup.SendAsync(client, token, "What is a custodian?");
        (await AssistantTestSetup.CountConversationsAsync(
            fixture, userId, TestContext.Current.CancellationToken)).ShouldBe(2);

        using var deleteAll = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Delete, "/api/v1/assistant/conversations").Auth(token),
            TestContext.Current.CancellationToken);
        deleteAll.StatusCode.ShouldBe(HttpStatusCode.OK);
        var data = await DataAsync(deleteAll);
        data.GetProperty("deleted").GetInt32().ShouldBe(2);
        (await AssistantTestSetup.CountConversationsAsync(
            fixture, userId, TestContext.Current.CancellationToken)).ShouldBe(0);

        using var deleteAgain = await client.SendAsync(
            new HttpRequestMessage(HttpMethod.Delete, "/api/v1/assistant/conversations").Auth(token),
            TestContext.Current.CancellationToken);
        deleteAgain.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await DataAsync(deleteAgain)).GetProperty("deleted").GetInt32().ShouldBe(0);

        (await AssistantTestSetup.CountAuditEventsAsync(
            fixture, "answered", TestContext.Current.CancellationToken)).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Stream_Emits_Meta_Deltas_And_Done_For_A_Stored_Reply()
    {
        await using var factory = AssistantTestSetup.CreateFactory(fixture);
        using var client = factory.CreateClient();
        var token = await AssistantTestSetup.AssistantUserAsync(client, factory);
        var other = await AssistantTestSetup.AssistantUserAsync(client, factory);

        var data = await AssistantTestSetup.SendAsync(client, token, "What is a tokenized stock?");
        var messageId = data.GetProperty("messageId").GetGuid();
        var expectedText = data.GetProperty("text").GetString()!;

        using var stream = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/assistant/messages/{messageId}/stream").Auth(token),
            TestContext.Current.CancellationToken);
        stream.StatusCode.ShouldBe(HttpStatusCode.OK);
        stream.Content.Headers.ContentType!.MediaType.ShouldBe("text/event-stream");
        var body = await stream.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        body.ShouldContain("event: meta");
        body.ShouldContain("event: delta");
        body.ShouldContain("event: done");
        body.ShouldContain("disclosure");

        var streamed = string.Concat(
            body.Split("event: delta\ndata: ", StringSplitOptions.RemoveEmptyEntries)
                .Skip(1)
                .Select(chunk => chunk.Split("\n\n", 2)[0])
                .Select(json => JsonDocument.Parse(json).RootElement.GetProperty("text").GetString()!));
        streamed.ShouldBe(expectedText);

        using var foreign = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/assistant/messages/{messageId}/stream").Auth(other),
            TestContext.Current.CancellationToken);
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Stream_Refuses_User_Role_Messages()
    {
        await using var factory = AssistantTestSetup.CreateFactory(fixture);
        using var client = factory.CreateClient();
        var token = await AssistantTestSetup.AssistantUserAsync(client, factory);

        var data = await AssistantTestSetup.SendAsync(client, token, "What is a tokenized stock?");
        var conversationId = data.GetProperty("conversationId").GetGuid();

        // The stored user message id is not exposed; fetch the conversation
        // detail to learn it, then prove the role guard rejects it.
        using var detailResponse = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/assistant/conversations/{conversationId}").Auth(token),
            TestContext.Current.CancellationToken);
        var detail = await DataAsync(detailResponse);
        var userMessageId = detail.GetProperty("messages").EnumerateArray()
            .First(message => message.GetProperty("role").GetString() == "user")
            .GetProperty("id").GetGuid();

        using var stream = await client.SendAsync(
            ComplianceTestUsers.Get($"/api/v1/assistant/messages/{userMessageId}/stream").Auth(token),
            TestContext.Current.CancellationToken);
        stream.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
