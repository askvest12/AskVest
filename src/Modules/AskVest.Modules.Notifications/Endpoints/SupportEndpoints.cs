using AskVest.Modules.Notifications.Services;
using AskVest.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AskVest.Modules.Notifications.Endpoints;

public static class SupportEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/support").WithTags("Support");

        group.MapPost("/tickets", CreateTicket)
            .WithName("CreateSupportTicket")
            .WithSummary("Create a support ticket. Rate limited and idempotent.")
            .WithMetadata(new RequiresIdempotencyAttribute())
            .RequireRateLimiting("strict");

        group.MapGet("/tickets", ListTickets)
            .WithName("ListSupportTickets")
            .WithSummary("The caller's support tickets, newest first.");

        group.MapGet("/tickets/{id:guid}", GetTicket)
            .WithName("GetSupportTicket")
            .WithSummary("One of the caller's support tickets.");
    }

    private static async Task<IResult> CreateTicket(
        HttpContext httpContext,
        SupportTicketService tickets,
        CreateTicketRequest? request,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return NotificationsResults.Error(new Error(
                ErrorCodes.ValidationFailed, "The support request is not valid.", ErrorType.Validation), httpContext);
        }

        var result = await tickets.CreateAsync(
            CurrentUserId(httpContext), request.Category ?? string.Empty, request.Message ?? string.Empty,
            cancellationToken);
        return result.IsSuccess
            ? NotificationsResults.Ok(result.Value, "Support ticket created.", httpContext)
            : NotificationsResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> ListTickets(
        HttpContext httpContext,
        SupportTicketService tickets,
        string? cursor = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        var result = await tickets.ListAsync(CurrentUserId(httpContext), cursor, limit, cancellationToken);
        return result.IsSuccess
            ? NotificationsResults.Ok(result.Value, "Support tickets loaded.", httpContext)
            : NotificationsResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> GetTicket(
        HttpContext httpContext,
        Guid id,
        SupportTicketService tickets,
        CancellationToken cancellationToken)
    {
        var result = await tickets.GetAsync(CurrentUserId(httpContext), id, cancellationToken);
        return result.IsSuccess
            ? NotificationsResults.Ok(result.Value, "Support ticket loaded.", httpContext)
            : NotificationsResults.Error(result.Error!, httpContext);
    }

    private static Guid CurrentUserId(HttpContext httpContext)
        => Guid.Parse(httpContext.User.FindFirst("sub")?.Value
            ?? throw new InvalidOperationException("The authenticated user id is missing."));
}
