namespace AskVest.Modules.Notifications.Endpoints;

public sealed record PreferenceUpdate(string? Category, bool Enabled);

public sealed record SetPreferencesRequest(IReadOnlyList<PreferenceUpdate>? Preferences);

public sealed record CreateTicketRequest(string? Category, string? Message);
