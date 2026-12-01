using System.Text.Json;

namespace AskVest.Modules.Portfolio.Contracts;

/// <summary>
/// The feed item plus its kind-specific public detail. Related carries only
/// user-meaningful fields; provider references, terms hashes, beneficiary
/// bank details, journal internals and idempotency keys never appear.
/// </summary>
public sealed record ActivityDetail(
    ActivityItem Item,
    JsonElement? Related);
