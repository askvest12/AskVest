namespace AskVest.Modules.Funding.Providers;

/// <summary>POST /api/v1/onramps request body.</summary>
internal sealed record YaraOnrampRequest(decimal Amount, string Reference);
