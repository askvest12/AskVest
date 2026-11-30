namespace AskVest.Modules.Identity.Contracts;

public sealed record UpdateProfileRequest(
    string? FullName,
    string? FirstName,
    string? LastName,
    bool? HideBalance,
    string? BaseCurrency,
    string? PreferredMode);
