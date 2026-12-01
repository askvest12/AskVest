using AskVest.Modules.Compliance.Services;
using AskVest.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AskVest.Modules.Compliance.Endpoints;

public static class KycEndpoints
{
    public static void MapKycEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/kyc/start", StartKycAsync)
            .WithName("StartKycVerification")
            .WithSummary("Start or resume identity verification with the configured provider.")
            .WithTags("Compliance")
            .WithMetadata(new IdempotencyExemptAttribute(), new ReturnsSecretsAttribute());

        group.MapGet("/kyc/status", GetKycStatusAsync)
            .WithName("GetKycVerificationStatus")
            .WithSummary("The caller's identity verification status, rejection category and attempt budget.")
            .WithTags("Compliance");
    }

    private static async Task<IResult> GetKycStatusAsync(
        HttpContext httpContext,
        Contracts.IRealMoneyGuard guard,
        CancellationToken cancellationToken)
    {
        var state = await guard.GetVerificationStateAsync(
            DocumentEndpoints.CurrentUserId(httpContext),
            cancellationToken);
        return ComplianceResults.Ok(new
        {
            status = state.Status,
            rejectionCode = state.RejectionCode,
            attemptsUsed = state.AttemptsUsed,
            attemptsRemaining = state.AttemptsRemaining,
            decidedAt = state.DecidedAt,
            expiresAt = state.ExpiresAt,
        }, "Verification status retrieved.", httpContext);
    }

    private static async Task<IResult> StartKycAsync(
        HttpContext httpContext,
        KycService kycService,
        CancellationToken cancellationToken)
    {
        var result = await kycService.StartAsync(
            DocumentEndpoints.CurrentUserId(httpContext),
            httpContext.TraceIdentifier,
            cancellationToken);
        return result.IsSuccess
            ? ComplianceResults.Ok(new
            {
                providerReference = result.Value.ProviderReference,
                sessionUrl = result.Value.SessionUrl,
                kycStatus = result.Value.KycStatus,
            }, "Verification session ready.", httpContext)
            : ComplianceResults.Error(result.Error!, httpContext);
    }
}
