using AskVest.Modules.Compliance.Contracts;
using AskVest.Modules.Gifts.Services;
using AskVest.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AskVest.Modules.Gifts.Endpoints;

public static class GiftsEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var real = api.MapGroup("/real/gifts")
            .RequireAuthorization(CompliancePolicyNames.RealEligible)
            .WithTags("Gifts");

        real.MapPost("", Create)
            .WithName("CreateGift")
            .WithSummary("Create a cash or token gift for an existing user. Returns the claim code once.")
            .WithMetadata(new IdempotencyExemptAttribute(), new ReturnsSecretsAttribute());

        real.MapGet("", List)
            .WithName("ListGifts")
            .WithSummary("Gifts the caller sent or received, newest first.");

        real.MapGet("/{id:guid}", Get)
            .WithName("GetGift")
            .WithSummary("One gift the caller sent or received.");

        real.MapPost("/{id:guid}/cancel", Cancel)
            .WithName("CancelGift")
            .WithSummary("Cancel a pending gift and return its value to the sender.")
            .WithMetadata(new RequiresIdempotencyAttribute());

        real.MapPost("/claim", Claim)
            .WithName("ClaimGift")
            .WithSummary("Claim a gift with its claim code. Bound to the addressed account.")
            .WithMetadata(new RequiresIdempotencyAttribute());
    }

    private static async Task<IResult> Create(
        HttpContext httpContext,
        GiftService gifts,
        CreateGiftRequest request,
        CancellationToken cancellationToken)
    {
        var idempotencyKey = httpContext.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return GiftsResults.Error(new Error(
                ErrorCodes.IdempotencyKeyMissing,
                "An Idempotency-Key header is required.",
                ErrorType.Validation), httpContext);
        }

        var result = await gifts.CreateAsync(
            CurrentUserId(httpContext),
            request.Kind,
            request.TokenId,
            request.AssetCode,
            request.Amount,
            request.RecipientEmail,
            request.Message,
            idempotencyKey.Trim(),
            cancellationToken);
        if (result.IsFailure)
        {
            return GiftsResults.Error(result.Error!, httpContext);
        }

        var creation = result.Value;
        var gift = creation.Gift;
        return GiftsResults.Created(new
        {
            id = gift.Id,
            kind = gift.Kind,
            assetCode = gift.AssetCode,
            tokenId = gift.TokenId,
            amount = gift.Amount.ToString("0.############################"),
            message = gift.Message,
            status = gift.Status,
            direction = "sent",
            expiresAt = gift.ExpiresAt,
            createdAt = gift.CreatedAt,
            claimCode = creation.ClaimCode,
        }, "Gift created. Share the claim code with the recipient.", httpContext);
    }

    private static async Task<IResult> List(
        HttpContext httpContext,
        GiftService gifts,
        CancellationToken cancellationToken)
    {
        var result = await gifts.ListAsync(CurrentUserId(httpContext), cancellationToken);
        return result.IsSuccess
            ? GiftsResults.Ok(result.Value.Select(SummaryPayload).ToList(), "Gifts loaded.", httpContext)
            : GiftsResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> Get(
        HttpContext httpContext,
        Guid id,
        GiftService gifts,
        CancellationToken cancellationToken)
    {
        var result = await gifts.GetAsync(CurrentUserId(httpContext), id, cancellationToken);
        return result.IsSuccess
            ? GiftsResults.Ok(SummaryPayload(result.Value), "Gift loaded.", httpContext)
            : GiftsResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> Cancel(
        HttpContext httpContext,
        Guid id,
        GiftService gifts,
        CancellationToken cancellationToken)
    {
        var result = await gifts.CancelAsync(CurrentUserId(httpContext), id, cancellationToken);
        return result.IsSuccess
            ? GiftsResults.Ok(new { cancelled = true }, "Gift cancelled.", httpContext)
            : GiftsResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> Claim(
        HttpContext httpContext,
        ClaimGiftRequest request,
        GiftService gifts,
        CancellationToken cancellationToken)
    {
        var result = await gifts.ClaimAsync(
            CurrentUserId(httpContext), request.ClaimCode, cancellationToken);
        return result.IsSuccess
            ? GiftsResults.Ok(SummaryPayload(result.Value), "Gift claimed.", httpContext)
            : GiftsResults.Error(result.Error!, httpContext);
    }

    private static object SummaryPayload(GiftSummary gift) => new
    {
        id = gift.Id,
        kind = gift.Kind,
        assetCode = gift.AssetCode,
        tokenId = gift.TokenId,
        amount = gift.Amount.ToString("0.############################"),
        message = gift.Message,
        status = gift.Status,
        direction = gift.Direction,
        expiresAt = gift.ExpiresAt,
        resolvedAt = gift.ResolvedAt,
        createdAt = gift.CreatedAt,
    };

    private static Guid CurrentUserId(HttpContext httpContext)
        => Guid.Parse(httpContext.User.FindFirst("sub")?.Value
            ?? throw new InvalidOperationException("The authenticated user id is missing."));
}
