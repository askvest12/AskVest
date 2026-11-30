using System.Text;
using AskVest.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests;

public sealed class DuplicatePropertyCheckMiddlewareTests
{
    private static DefaultHttpContext CreateContext(string body)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Request.ContentLength = context.Request.Body.Length;
        context.Response.Body = new MemoryStream();
        context.RequestServices = new ServiceCollection()
            .AddSingleton<IOptions<JsonOptions>>(Options.Create(new JsonOptions()))
            .BuildServiceProvider();
        return context;
    }

    [Fact]
    public async Task Malformed_json_passes_through_for_the_model_binder()
    {
        var context = CreateContext("{bad json");
        var nextCalled = false;
        var middleware = new DuplicatePropertyCheckMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        nextCalled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        context.Request.Body.Position.ShouldBe(0);
    }

    [Fact]
    public async Task Duplicate_property_is_rejected_with_the_envelope()
    {
        var context = CreateContext("""{"email":"a@b.co","email":"c@d.co"}""");
        var middleware = new DuplicatePropertyCheckMiddleware(_ => Task.CompletedTask);

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        context.Response.Body.Position = 0;
        using var document = await System.Text.Json.JsonDocument.ParseAsync(
            context.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
        document.RootElement.GetProperty("error").GetProperty("code").GetString()
            .ShouldBe("validation.failed");
    }

    [Fact]
    public async Task Valid_json_passes_through()
    {
        var context = CreateContext("""{"email":"a@b.co","password":"x"}""");
        var nextCalled = false;
        var middleware = new DuplicatePropertyCheckMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        nextCalled.ShouldBeTrue();
    }
}
