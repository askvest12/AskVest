namespace AskVest.Modules.Portfolio.Contracts;

/// <summary>
/// One onboarding checklist step. Status is done, pending or locked;
/// locked means an earlier real condition has not been met yet.
/// EstimatedMinutes is set only where the design gives a meaningful time.
/// </summary>
public sealed record OnboardingChecklistStep(
    string Id,
    string Status,
    int? EstimatedMinutes);

/// <summary>
/// The finish-setup card. Every step is derived from real state in the
/// owning modules on each call; nothing is stored and no client input can
/// mark a step done.
/// </summary>
public sealed record OnboardingChecklist(
    int Completed,
    int Total,
    IReadOnlyList<OnboardingChecklistStep> Steps);
